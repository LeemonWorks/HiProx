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
  if(Type=="PROCESS-NAME"&&Action is "MAIN" or "DIRECT" or "REJECT"&&Regex.IsMatch(Value??"",@"^[\p{L}0-9_. +()\-]{1,100}\.exe$",RegexOptions.IgnoreCase))return this;
  if(Action is not ("MAIN" or "REJECT" or "DIRECT"))throw new InvalidDataException("不支持的分流动作");
  string raw=Value?.Trim()??"";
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
 public string Compile()=>$"{Type},{Value},{Action}"+(Type.StartsWith("IP-")?",no-resolve":"");
 internal bool Includes(string host,IPAddress ip){
  if(ip!=null)return Type.StartsWith("IP-")&&RuleNetwork.Parse(Value).Contains(ip);
  return Type=="DOMAIN"?host==Value:Type=="DOMAIN-SUFFIX"&&(host==Value||host.EndsWith("."+Value,StringComparison.Ordinal));
 }
 public static int Match(IEnumerable<UserRule> rules,string host){
  host=host.Trim();
  if(!IPAddress.TryParse(host,out var ip))host=Domain(host);
  int i=0;
  foreach(var rule in rules){
   if(rule.Enabled&&rule.Includes(host,ip))return i;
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
  if(pref.Global)return "MAIN";
  int i=Match(pref.Rules,host);
  if(i>=0)return pref.Rules[i].Action;
  return pref.AI!=""?"AI":"MAIN";
 }
 static bool Covers(UserRule earlier,UserRule later){
  if(!earlier.Enabled)return false;
  if(later.Type=="PROCESS-NAME")return earlier.Type==later.Type&&earlier.Value.Equals(later.Value,StringComparison.OrdinalIgnoreCase);
  if(later.Type.StartsWith("IP-")){
   if(earlier.Type!=later.Type)return false;
   var a=RuleNetwork.Parse(earlier.Value);var b=RuleNetwork.Parse(later.Value);
   return a.PrefixLength<=b.PrefixLength&&a.Contains(b.BaseAddress);
  }
  return (earlier.Type=="DOMAIN-SUFFIX"||later.Type=="DOMAIN")&&earlier.Includes(later.Value,null);
 }
 public static string[] Warnings(List<UserRule> rules){
  var alerts=new List<string>();
  for(int i=0;i<rules.Count;i++){
   var item=rules[i];if(!item.Enabled)continue;
   if(Engine.Lan.Any(x=>Covers(x,item))){alerts.Add($"第 {i+1} 条在本地直连范围内，不会生效");continue;}
   for(int j=0;j<i;j++)if(Covers(rules[j],item)){
    alerts.Add($"第 {i+1} 条已被第 {j+1} 条完全覆盖，可调整顺序");break;
   }
  }
  return alerts.ToArray();
 }
 public static string Preview(List<UserRule> rules,string host){
  if(string.IsNullOrWhiteSpace(host))return "";
  if(Match(Engine.Lan,host)>=0)return "本地地址 · 优先直连";
  int i=Match(rules,host);
  if(i<0)return "未命中自定义规则，将继续检查内置分流";
  string to=rules[i].Action switch{"MAIN"=>"主线路","DIRECT"=>"直连",_=>"拦截"};
  return $"命中第 {i+1} 条 · {to}";
 }
}
