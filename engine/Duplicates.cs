using System.Net.Http.Json;
using System.Globalization;

static class NodeIdentity {
 internal static (string Signature,string Legacy) Signatures(Map definition){
  string legacy=Hash(definition.OrderBy(x=>x.Key));
  var canonical=new Map(definition);
  canonical["server"]=Host(definition["server"].ToString());
  string type=definition["type"].ToString().ToLowerInvariant();
  canonical["type"]=type;
  if((type is "vless" or "vmess" or "tuic")&&
     Guid.TryParseExact(definition.GetValueOrDefault("uuid")?.ToString(),"D",out var uuid))
   canonical["uuid"]=uuid.ToString("D");
  if(int.TryParse(definition.GetValueOrDefault("port")?.ToString(),NumberStyles.None,CultureInfo.InvariantCulture,out int port))
   canonical["port"]=port;
  if((type is "vless" or "vmess" or "socks5" or "http")&&definition.GetValueOrDefault("tls") is false)
   canonical.Remove("tls");
  if(definition.GetValueOrDefault("network") is "" or "tcp" or "raw")canonical.Remove("network");
  if(type=="hysteria2")canonical.TryAdd("handshake-timeout",10);
  if(type=="vless"){
   if(canonical.GetValueOrDefault("alterId")?.ToString()=="0")canonical.Remove("alterId");
   if(canonical.GetValueOrDefault("cipher") is "auto" or "none")canonical.Remove("cipher");
   if(canonical.GetValueOrDefault("encryption") is "" or "none")canonical.Remove("encryption");
   if(canonical.GetValueOrDefault("flow") is "")canonical.Remove("flow");
  }
  var tree=JsonSerializer.SerializeToElement(canonical);
  return (Hash(Ordered(tree)),legacy);
 }

 static string Hash<T>(T value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

 static object Ordered(JsonElement value,bool headers=false){
  return value.ValueKind switch{
   JsonValueKind.Object=>OrderedMap(value,headers),
   JsonValueKind.Array=>value.EnumerateArray().Select(x=>Ordered(x)).ToArray(),
   _=>value
  };
 }

 static Map OrderedMap(JsonElement value,bool headers){
  var properties=value.EnumerateObject().ToArray();
  bool fold=headers&&properties.Select(x=>x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()==properties.Length;
  return properties.Select(x=>(Name:fold?x.Name.ToLowerInvariant():x.Name,Value:Ordered(x.Value,x.Name=="headers")))
   .OrderBy(x=>x.Name,StringComparer.Ordinal).ToDictionary(x=>x.Name,x=>x.Value,StringComparer.Ordinal);
 }

 static string Host(string value){
  if(IPAddress.TryParse(value,out var ip))return ip.ToString();
  try{return new IdnMapping().GetAscii(value.TrimEnd('.')).ToLowerInvariant();}
  catch(ArgumentException){return value.ToLowerInvariant();}
 }

 internal static string Entry(Map definition)=>Host(definition["server"].ToString())+"|"+definition.GetValueOrDefault("port");

 internal static void InheritSelections(Pref pref,IEnumerable<Line> lines){
  var aliases=lines.Where(x=>x.LegacySignature!=x.Signature&&x.LegacySignature!=null)
   .GroupBy(x=>x.LegacySignature).ToDictionary(g=>g.Key,g=>g.First().Signature);
  if(aliases.Count==0)return;
  string Resolve(string id)=>id==null?null:aliases.GetValueOrDefault(id,id);
  pref.Last=Resolve(pref.Last);
  pref.ManualPrimary=Resolve(pref.ManualPrimary);
  pref.Backup=Resolve(pref.Backup);
  pref.Backup2=Resolve(pref.Backup2);
  foreach(var key in pref.Selections.Keys.ToArray())pref.Selections[key]=Resolve(pref.Selections[key]);
  for(int i=0;i<pref.Favorites.Count;i++)pref.Favorites[i]=Resolve(pref.Favorites[i]);
 }

 internal static void InheritJournal(Dictionary<string,StabilityRecord> journal,IEnumerable<Line> lines){
  foreach(var group in lines.Where(x=>x.LegacySignature!=null&&x.LegacySignature!=x.Signature).GroupBy(x=>x.Signature)){
   if(journal.TryGetValue(group.Key,out var current)&&
      (current.Days.Count>0||current.LastSeen!=default||current.LastFailure!=default))continue;
   var record=group.Select(x=>journal.GetValueOrDefault(x.LegacySignature)).Where(x=>x!=null)
    .OrderByDescending(x=>x.Days.LastOrDefault()?.Day??x.LastSeen).ThenByDescending(x=>x.LastSeen).FirstOrDefault();
   if(record!=null)journal[group.Key]=record;
  }
 }
}

partial class Engine {
 readonly CancellationTokenSource checkStop=new();
 readonly List<int> checkPorts=new();
 public int ReferencePort,MainProbePort;
 internal string CheckUrl="https://api.ipify.org/";
 public bool Checking {get; private set;}
 void ConfigureChecks(Map cfg,List<string> rules,int apiPort){
  checkPorts.Clear();
  do{ReferencePort=FreePort(Port);}while(ReferencePort==apiPort);
  var listeners=new List<Map>();
  string route=!Pref.Global&&Pref.AI!=""?"AI":"MAIN";
  listeners.Add(new(){["type"]="http",["name"]="diagnostic",["listen"]="127.0.0.1",["port"]=ReferencePort,["proxy"]=route});
  rules.Insert(0,"IN-NAME,diagnostic,"+route);
  MainProbePort=ReferencePort;
  if(route!="MAIN"){
   do{MainProbePort=FreePort(Port);}while(MainProbePort==apiPort||MainProbePort==ReferencePort);
   listeners.Add(new(){["type"]="http",["name"]="udpcompare",["listen"]="127.0.0.1",["port"]=MainProbePort,["proxy"]="MAIN"});
   rules.Insert(0,"IN-NAME,udpcompare,MAIN");
  }
  cfg["listeners"]=listeners;
  int count=Pref.Exclude.Contains("出口重复")?4:1;
  var groups=Routes.Select(r=>new{name=r.Key,type="select",proxies=r.Pool.Select(x=>x.Id).Append("REJECT")}).ToList();
  for(int i=0;i<count;i++){
   int port;
   do{port=FreePort(Port);}while(port==apiPort||port==ReferencePort||port==MainProbePort||checkPorts.Contains(port));
   checkPorts.Add(port);
   string key="CHECK"+i;
   groups.Add(new{name=key,type="select",proxies=Lines.Where(x=>!x.Filtered).Select(x=>x.Id)});
   listeners.Add(new(){["type"]="http",["name"]="local"+i,["listen"]="127.0.0.1",["port"]=port,["proxy"]=key});
   rules.Insert(0,"IN-NAME,local"+i+","+key);
  }
  do{benchPort=FreePort(Port);}while(benchPort==apiPort||benchPort==ReferencePort||benchPort==MainProbePort||checkPorts.Contains(benchPort));
  groups.Add(new{name="BENCH",type="select",proxies=Lines.Where(x=>!x.Excluded).Select(x=>x.Id).Prepend("REJECT")});
  listeners.Add(new(){["type"]="http",["name"]="bench",["listen"]="127.0.0.1",["port"]=benchPort,["proxy"]="BENCH"});
  rules.Insert(0,"IN-NAME,bench,BENCH");
  cfg["listeners"]=listeners;cfg["proxy-groups"]=groups;
 }
 internal async Task<string> CheckExit(int lane,Line line){
  using var timeout=CancellationTokenSource.CreateLinkedTokenSource(checkStop.Token);
  timeout.CancelAfter(6500);
  var token=timeout.Token;
  using var response=await Api.PutAsJsonAsync("proxies/CHECK"+lane,new{name=line.Id},token);
  response.EnsureSuccessStatusCode();
  using var client=new HttpClient(new HttpClientHandler{Proxy=new WebProxy("http://127.0.0.1:"+checkPorts[lane]),AllowAutoRedirect=false}){MaxResponseContentBufferSize=128};
  var value=await client.GetStringAsync(CheckUrl,token);
  return IPAddress.TryParse(value.Trim(),out var ip)?ip.ToString():null;
 }
 internal void MarkDuplicates(){
  var entries=new HashSet<string>();var exits=new HashSet<string>();
  var active=Routes.Select(r=>r.Active).ToHashSet();
  var byEntry=Pref.Exclude.Contains("入口重复");var byExit=Pref.Exclude.Contains("出口重复");
  foreach(var l in Lines.Where(l=>!l.Filtered).OrderByDescending(active.Contains).ThenBy(l=>l.Q.Failures>0).ThenBy(l=>l.IsNotice)){
   l.Duplicate=null;
   if(!active.Contains(l)){
    if(byEntry&&l.Entry!=null&&entries.Contains(l.Entry))l.Duplicate="入口重复";
    else if(byExit&&l.Exit!=null&&exits.Contains(l.Exit))l.Duplicate="出口重复";
   }
   if(!l.Excluded){entries.Add(l.Entry);exits.Add(l.Exit);}
  }
 }
 public async void BeginChecks(){
  bool byEntry=Pref.Exclude.Contains("入口重复"),byExit=Pref.Exclude.Contains("出口重复");
  if(Closed||Checking||!byEntry&&!byExit)return;
  Checking=true;
  try{
   var lines=new Queue<Line>(Lines.Where(x=>!x.Filtered).OrderByDescending(x=>Routes.Any(r=>r.Active==x)));
   int unknown=0;
   async Task Worker(int lane){
    while(!Closed&&lines.TryDequeue(out var line)){
     if(byEntry){
      line.Entry=null;
      try{
       using var ct=CancellationTokenSource.CreateLinkedTokenSource(checkStop.Token);ct.CancelAfter(3000);
       string host=line.Def["server"].ToString();
       var ips=await Dns.GetHostAddressesAsync(host,ct.Token);
       if(ips.Length==1&&line.Def.TryGetValue("port",out var port))line.Entry=ips[0]+"|"+port;
      }catch(Exception ex)when(ex is System.Net.Sockets.SocketException or OperationCanceledException or ArgumentException){}
     }
     if(byExit){
      line.Exit=null;
      try{
       line.Exit=await CheckExit(lane,line);
       if(!Closed&&line.Exit!=null&&line.Track.Observe(new(DateTime.UtcNow,line.Exit,"","","")))Log("节点出口变化 · "+line.Name);
      }
      catch(Exception ex)when(ex is HttpRequestException or OperationCanceledException or ObjectDisposedException){}
     }
     if(Closed)return;
     if(byEntry&&line.Entry==null||byExit&&line.Exit==null)unknown++;
    }
   }
   await Task.WhenAll(Enumerable.Range(0,byExit?3:6).Select(Worker));
   if(!Closed){
    MarkDuplicates();
    Log($"判重完成 · 排除 {Lines.Count(x=>x.Duplicate!=null)} 条 · 未完全确认 {unknown} 条");
   }
  }catch(Exception ex){if(!Closed)Log("判重未完成 · "+Shell.ErrorHint(ex));}
  finally{Checking=false;}
 }
}
