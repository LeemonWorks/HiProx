#if !NET6_0
using RuleNetwork=System.Net.IPNetwork;
#endif
using System.Globalization;
using System.Net.Sockets;

record UserRule(string Type,string Value,string Action,bool Enabled=true){
 internal static string Domain(string raw){
  try{
   var ascii=new IdnMapping{UseStd3AsciiRules=true}.GetAscii(raw).ToLowerInvariant();
   if(ascii.EndsWith('.'))ascii=ascii[..^1];
   if(ascii.Length is >0 and <=253&&!IPAddress.TryParse(ascii,out _)&&
      ascii.Split('.').All(x=>Regex.IsMatch(x,@"^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$")))return ascii;
  }catch(ArgumentException){}
  throw new InvalidDataException("请输入纯域名，例如 example.com，不带网址前缀、端口或通配符");
 }
 public UserRule Normalize(){
  if(Action is not ("MAIN" or "REJECT" or "DIRECT"))throw new InvalidDataException("不支持的分流动作");
  string raw=Value?.Trim()??"";
  if(Type=="PROCESS-NAME")return this with{Value=ProcessName(raw)};
  if(Type=="DOMAIN-KEYWORD"){
   if(!Regex.IsMatch(raw,@"\A[A-Za-z0-9.-]{1,253}\z"))throw new InvalidDataException("域名关键词仅支持英文字母、数字、点和连字符");
   return this with{Value=raw.ToLowerInvariant()};
  }
  if(raw.Length==0||raw.Any(c=>c==','||char.IsControl(c)||char.IsWhiteSpace(c)))throw new InvalidDataException("请输入单个域名或网段，不能包含逗号或空格");
  if(Type is "DOMAIN" or "DOMAIN-SUFFIX")return this with{Value=Domain(raw)};
  if(Type is not ("IP-CIDR" or "IP-CIDR6"))throw new InvalidDataException("不支持的规则类型");
  bool v6=Type=="IP-CIDR6";
  var pair=raw.Split('/');
  if(pair.Length>2||raw.Contains('%')||!IPAddress.TryParse(pair[0],out var address)||
    v6!=(address.AddressFamily==AddressFamily.InterNetworkV6)||!v6&&address.ToString()!=pair[0])
   throw new InvalidDataException(v6?"请输入 IPv6 地址或网段":"请输入 IPv4 地址或网段");
  if(!RuleNetwork.TryParse(raw+(pair.Length==1?(v6?"/128":"/32"):""),out var range))
   throw new InvalidDataException("网段或前缀长度错误，请使用网络起始地址，例如 192.0.2.0/24");
  return this with{Value=range.ToString()};
 }
 static string ProcessName(string raw){
  if(!Regex.IsMatch(raw,@"\A[\p{L}0-9_. +()\-]{1,100}\.[Ee][Xx][Ee]\z"))
   throw new InvalidDataException("请输入 .exe 文件名，例如 chrome.exe，不带路径或通配符");
  return raw;
 }
 public string Compile()=>$"{Type},{Value},{Action}"+(Type.StartsWith("IP-")?",no-resolve":"");
 internal bool Includes(string host,IPAddress ip,string process=null){
  if(Type=="PROCESS-NAME")return Value.Equals(process,StringComparison.OrdinalIgnoreCase);
  if(ip!=null)return Type.StartsWith("IP-")&&RuleNetwork.Parse(Value).Contains(ip);
  return Type switch{
   "DOMAIN"=>host==Value,
   "DOMAIN-SUFFIX"=>host!=null&&(host==Value||host.EndsWith("."+Value,StringComparison.Ordinal)),
   "DOMAIN-KEYWORD"=>host?.Contains(Value,StringComparison.Ordinal)==true,
   _=>false
  };
 }
 static (string Host,IPAddress Ip,string Process) Target(string host,string process){
  host=host?.Trim();
  process=process?.Trim();
  IPAddress ip=null;
  host=string.IsNullOrEmpty(host)||IPAddress.TryParse(host,out ip)?null:Domain(host);
  return (host,ip,string.IsNullOrEmpty(process)?null:ProcessName(process));
 }
 public static int Match(IEnumerable<UserRule> rules,string host,string process=null){
  var target=Target(host,process);
  int i=0;
  foreach(var rule in rules){
   if(rule.Enabled&&rule.Includes(target.Host,target.Ip,target.Process))return i;
   i++;
  }
  return -1;
 }
 public static List<UserRule> Read(JsonElement m){
  var rows=m.GetProperty("rules").Deserialize<List<UserRule>>()??throw new InvalidDataException("缺少规则");
  for(int i=0;i<rows.Count;i++){
   try{rows[i]=rows[i]?.Normalize()??throw new InvalidDataException("空规则");}
   catch(InvalidDataException ex){throw new InvalidDataException($"第 {i+1} 条 · "+ex.Message,ex);}
  }
  return rows;
 }
 public static string Policy(Pref pref,string host){
  var target=Target(host,null);
  return Engine.OrderedRules(pref).FirstOrDefault(x=>x.Rule.Includes(target.Host,target.Ip)).Rule?.Action??"MAIN";
 }
 static bool Covers(UserRule earlier,UserRule later){
  if(!earlier.Enabled)return false;
  if(later.Type=="PROCESS-NAME")return earlier.Type==later.Type&&earlier.Value.Equals(later.Value,StringComparison.OrdinalIgnoreCase);
  if(later.Type.StartsWith("IP-")){
   if(earlier.Type!=later.Type)return false;
   var a=RuleNetwork.Parse(earlier.Value);var b=RuleNetwork.Parse(later.Value);
   return a.PrefixLength<=b.PrefixLength&&a.Contains(b.BaseAddress);
  }
  return later.Type switch{
   "DOMAIN"=>earlier.Includes(later.Value,null),
   "DOMAIN-SUFFIX"=>earlier.Type is ("DOMAIN-SUFFIX" or "DOMAIN-KEYWORD")&&earlier.Includes(later.Value,null),
   "DOMAIN-KEYWORD"=>earlier.Type=="DOMAIN-KEYWORD"&&earlier.Includes(later.Value,null),
   _=>false
  };
 }
 public static string[] Warnings(List<UserRule> rules,IEnumerable<RemoteRuleSet> sets=null){
  if(rules.Count==0)return Array.Empty<string>();
  var alerts=new List<string>();
  var remoteTargets=(sets??Array.Empty<RemoteRuleSet>()).Where(x=>x.Enabled)
   .SelectMany(set=>set.Rules.Select(rule=>(Rule:rule,Set:set)))
   .ToLookup(x=>RuleKey(x.Rule));
  for(int i=0;i<rules.Count;i++){
   var item=rules[i];if(!item.Enabled)continue;
   if(Engine.Lan.Any(x=>Covers(x,item))){alerts.Add($"第 {i+1} 条在本地直连范围内，不会生效");continue;}
   for(int j=0;j<i;j++)if(Covers(rules[j],item)){
    var conflict=rules[j].Action!=item.Action?"（动作冲突）":"";
    alerts.Add($"第 {i+1} 条已被第 {j+1} 条完全覆盖{conflict}，可调整顺序");break;
   }
   var remote=remoteTargets[RuleKey(item)].FirstOrDefault(x=>x.Rule.Action!=item.Action).Set;
   if(remote!=null)alerts.Add($"冲突：第 {i+1} 条与远程规则集「{remote.Name}」的目标相同、动作不同，自定义规则优先");
  }
  return alerts.ToArray();
 }
 static (string Type,string Value) RuleKey(UserRule rule)=>
  (rule.Type,rule.Type=="PROCESS-NAME"?rule.Value.ToUpperInvariant():rule.Value);

 static string ActionLabel(string action)=>action switch{
  "DIRECT"=>"直连","REJECT"=>"拦截","AI"=>"AI 专线","GOOGLE"=>"Google 专线",_=>"主线路"
 };
 public static string Preview(List<UserRule> rules,string host)=>Preview(new Pref{Rules=rules},host,null).Result;
 public static (string Result,string Conflict) Preview(Pref pref,string host,string process){
  var target=Target(host,process);
  if(target.Host==null&&target.Ip==null&&target.Process==null)return ("","");
  var matches=Engine.OrderedRules(pref).Where(x=>x.Rule.Includes(target.Host,target.Ip,target.Process));
  using var entries=matches.GetEnumerator();
  if(!entries.MoveNext()){
   string fallback=pref.Global?"全局模式 · 主线路":target.Ip==null&&target.Host==null?
    "还需目的地址才能检查内置分流":"未命中可离线判断的规则 · 由内核继续检查 GEOIP 和兜底规则";
   return (fallback,"");
  }
  var winner=entries.Current;
  string result=winner.Source=="本地地址"?"本地地址 · 优先直连":$"命中{winner.Source} · {ActionLabel(winner.Rule.Action)}";
  while(entries.MoveNext()){
   var later=entries.Current;
   if(later.Rule.Action!=winner.Rule.Action)
    return (result,$"冲突：{later.Source}也匹配（{ActionLabel(later.Rule.Action)}），以{winner.Source}为准");
  }
  return (result,"");
 }
}
