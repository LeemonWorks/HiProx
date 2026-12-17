using YamlDotNet.Core;
using YamlDotNet.Core.Events;

partial class Pref{
 public List<RemoteRuleSet> RemoteRuleSets {get;set;}=new();
}

sealed record RemoteRuleSet(Guid Id,string Name,string Url,string Action,bool Enabled,
 DateTimeOffset Updated,UserRule[] Rules);

static class RemoteRules{
 internal const int MaxSets=16;
 const int MaxRules=2000,MaxBytes=512*1024;
 static readonly UTF8Encoding Utf8=new(false,true);
 static readonly HttpClient Client=new(new HttpClientHandler{
  AllowAutoRedirect=false,UseCookies=false,MaxResponseHeadersLength=16
 });

 internal static Uri Address(string value){
  value=value?.Trim();
  if(string.IsNullOrEmpty(value)||value.Length>2048||!value.StartsWith("https://",StringComparison.OrdinalIgnoreCase)||
     value.Any(c=>char.IsWhiteSpace(c)||char.IsControl(c)||c is '#' or '\\')||
     !Uri.TryCreate(value,UriKind.Absolute,out var uri)||uri.Scheme!=Uri.UriSchemeHttps||
     uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)||
     uri.UserInfo!=""||value[8..].Split('/','?')[0].Contains('@'))
   throw new InvalidDataException("请输入 HTTPS 地址，不能含凭据或片段");
  return uri;
 }

 static string Name(string value){
  value=value?.Trim();
  if(string.IsNullOrEmpty(value)||value.Length>80||value.Any(char.IsControl))
   throw new InvalidDataException("规则集名称须为 1–80 个字符");
  return value;
 }

 static void CheckAction(string action){
  if(action is not ("DIRECT" or "REJECT" or "MAIN"))throw new InvalidDataException("不支持的分流动作");
 }

 internal static void Validate(IReadOnlyList<RemoteRuleSet> sets){
  if(sets==null||sets.Count>MaxSets)throw new InvalidDataException($"远程规则集最多 {MaxSets} 个");
  var ids=new HashSet<Guid>();
  var addresses=new HashSet<string>(StringComparer.Ordinal);
  foreach(var set in sets){
   if(set==null||set.Id==Guid.Empty||!ids.Add(set.Id)||!addresses.Add(Address(set.Url).AbsoluteUri)||
      set.Name!=Name(set.Name)||set.Updated==default||set.Rules==null||set.Rules.Length is 0 or >MaxRules)
    throw new InvalidDataException("远程规则集缓存无效");
   CheckAction(set.Action);
   if(set.Rules.Any(rule=>rule==null||!rule.Enabled||rule.Action!=set.Action||rule!=rule.Normalize()))
    throw new InvalidDataException("远程规则集缓存含无效规则");
  }
 }

 internal static UserRule[] Parse(string text,string action){
  CheckAction(action);
  if(text.Length>MaxBytes)throw new InvalidDataException("规则集超过 512 KiB");
  var rows=new List<UserRule>();
  void Add(string value){
   if(rows.Count==MaxRules)throw new InvalidDataException($"规则集最多 {MaxRules} 条");
   var fields=value.Split(',',StringSplitOptions.TrimEntries);
   bool goodOption=fields.Length==3&&fields[0] is ("IP-CIDR" or "IP-CIDR6")&&fields[2]=="no-resolve";
   try{
    if(fields.Length!=2&&!goodOption)
     throw new InvalidDataException("请使用 类型,目标 格式，仅 IP 网段允许 no-resolve，不填写动作");
    rows.Add(new UserRule(fields[0],fields[1],action).Normalize());
   }catch(InvalidDataException ex){throw new InvalidDataException($"远程规则第 {rows.Count+1} 条 · {ex.Message}",ex);}
  }
  text=text.TrimStart('\uFEFF');
  using var lines=new StringReader(text);
  string line;
  do{line=lines.ReadLine()?.Trim();}while(line!=null&&(line==""||line.StartsWith('#')));
  if(line==null)throw new InvalidDataException("规则集没有规则");
  if(Regex.IsMatch(line,@"\A[A-Z0-9-]+\s*,")){
   do{
    line=line.Trim();
    if(line!=""&&!line.StartsWith('#'))Add(line);
   }while((line=lines.ReadLine())!=null);
  }else{
   try{
    var yaml=new Parser(new StringReader(text));
    yaml.Consume<StreamStart>();
    yaml.Consume<DocumentStart>();
    yaml.Consume<MappingStart>();
    if(yaml.Consume<Scalar>().Value!="payload")throw new InvalidDataException("YAML 规则集需要 payload 列表");
    yaml.Consume<SequenceStart>();
    while(yaml.TryConsume<Scalar>(out var rule)){
     if(rule.Style is ScalarStyle.Folded or ScalarStyle.Literal||rule.Value.Any(char.IsControl))
      throw new InvalidDataException("YAML payload 规则须为单行");
     Add(rule.Value);
    }
    yaml.Consume<SequenceEnd>();
    yaml.Consume<MappingEnd>();
    yaml.Consume<DocumentEnd>();
    yaml.Consume<StreamEnd>();
   }catch(YamlException){throw new InvalidDataException("需要纯文本规则或仅含 payload 列表的 Clash classical YAML");}
  }
  if(rows.Count==0)throw new InvalidDataException("规则集没有规则");
  return rows.ToArray();
 }

 internal static async Task<UserRule[]> DownloadAsync(Uri address,string action,HttpClient client,CancellationToken token=default){
  address=Address(address.OriginalString);
  using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
  timeout.CancelAfter(TimeSpan.FromSeconds(20));
  token=timeout.Token;
  try{
   using var reply=await client.GetAsync(address,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
   if((int)reply.StatusCode is >=300 and <400)throw new InvalidDataException("规则集地址不应重定向，请填写最终 HTTPS 地址");
   if(reply.StatusCode!=HttpStatusCode.OK)throw new InvalidDataException($"规则集返回 HTTP {(int)reply.StatusCode}");
   var length=reply.Content.Headers.ContentLength;
   if(length>MaxBytes)throw new InvalidDataException("规则集超过 512 KiB");
   using var input=await reply.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
   using var body=new MemoryStream();
   var buffer=new byte[8192];
   int n;
   while((n=await input.ReadAsync(buffer.AsMemory(),token).ConfigureAwait(false))!=0){
    if(body.Length+n>MaxBytes)throw new InvalidDataException("规则集超过 512 KiB");
    body.Write(buffer,0,n);
   }
   token.ThrowIfCancellationRequested();
   if(length.HasValue&&body.Length!=length.Value)throw new InvalidDataException("规则集下载不完整");
   return Parse(Utf8.GetString(body.GetBuffer(),0,(int)body.Length),action);
  }catch(DecoderFallbackException){throw new InvalidDataException("规则集必须使用 UTF-8 编码");}
 }

 internal static async Task<List<RemoteRuleSet>> ChangeAsync(IReadOnlyList<RemoteRuleSet> sets,JsonElement message,
     HttpClient client=null,CancellationToken token=default){
  var next=sets.ToList();
  string Text(string key)=>message.GetProperty(key).GetString();
  string command=Text("command");
  if(command=="add"){
   if(next.Count>=MaxSets)throw new InvalidDataException($"远程规则集最多 {MaxSets} 个");
   var name=Name(Text("name"));
   var address=Address(Text("url"));
   var action=Text("action");
   CheckAction(action);
   if(next.Any(s=>Address(s.Url).AbsoluteUri==address.AbsoluteUri))throw new InvalidDataException("此规则集已添加");
   // Keep the entered URL for subsequent requests, including its query string.
   var rules=await DownloadAsync(address,action,client??Client,token).ConfigureAwait(false);
   next.Add(new(Guid.NewGuid(),name,address.OriginalString,action,true,DateTimeOffset.UtcNow,rules));
   return next;
  }
  if(!Guid.TryParse(Text("id"),out var id))throw new InvalidDataException("规则集标识无效");
  int index=next.FindIndex(x=>x.Id==id);
  if(index<0)throw new InvalidDataException("规则集已变化");
  var set=next[index];
  switch(command){
   case "update":
    var rules=await DownloadAsync(Address(set.Url),set.Action,client??Client,token).ConfigureAwait(false);
    next[index]=set with{Updated=DateTimeOffset.UtcNow,Rules=rules};
    break;
   case "enable":
    next[index]=set with{Enabled=message.GetProperty("enabled").GetBoolean()};
    break;
   case "remove":
    next.RemoveAt(index);
    break;
   default:throw new InvalidDataException("无效的规则集操作");
  }
  return next;
 }
}
