using System.Net.Http.Json;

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
