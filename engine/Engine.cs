using System.Net.Sockets;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;

class Route(string key,string region,List<Line> pool){
 public string Key=key,Region=region;
 public List<Line> Pool=pool;
 public Line Active;
 public Line Pinned, PreferredBackup,Secondary;
 public bool Paused;
 public string MissingFirst="",MissingSecond="";
 public StrategySettings Settings=new();
 public DateTime SelectedAt;
 public bool Allowed(Line line){
  var origin=Active??StartupSelection;
  if(line.Excluded||line.Signature==origin?.Signature)return false;
  if(Settings.SameRegion&&origin!=null&&(origin.Region=="其他"||line.Region!=origin.Region))return false;
  if(Settings.StopOnExhaustion&&Key=="MAIN"&&origin!=null&&line!=PreferredBackup&&line!=Secondary)return false;
  return true;
 }
 internal Line StartupSelection,PerformanceCandidate;
 public Policy Policy=new();
 public IEnumerable<Line> Ranked=>Pool.Where(x=>!x.Excluded&&x.Q.Ready(DateTime.UtcNow)).OrderByDescending(x=>x.Region==Region).ThenBy(x=>x.IsNotice).ThenBy(x=>x.Diversity(Active)).ThenByDescending(x=>x.Merit);
 // Keep healthy standbys in promotion order. Score only fills open slots.
 readonly List<Line> standby=new(2);
 internal int Epoch;
 public IEnumerable<Line> Backups=>ReadyOrder(DateTime.UtcNow);
 internal Line[] ReadyOrder(DateTime now){

  bool Ready(Line l)=>l!=null&&Allowed(l)&&l.ProbeEpoch==Epoch&&l.Available(now);
  standby.RemoveAll(l=>!Ready(l));
  var preferred=Ready(PreferredBackup)?PreferredBackup:null;
  if(Secondary==null&&standby.Count==2&&(Region==""||standby.All(x=>x.Region==Region))&&(preferred==null||standby[0]==preferred))return standby.ToArray();
  var ranked=Pool.Where(Ready).OrderBy(l=>l.IsNotice).ThenBy(l=>l.Diversity(Active??StartupSelection))
   .ThenByDescending(l=>l.Merit).ThenBy(l=>l.Id,StringComparer.Ordinal);
  IEnumerable<Line> keep=standby;
  if(Ready(Secondary))keep=keep.Prepend(Secondary);
  if(preferred!=null)keep=keep.Prepend(preferred);
  var ordered=keep.Concat(ranked);
  if(Region!="")ordered=ordered.Where(l=>l.Region==Region).Concat(ordered.Where(l=>l.Region!=Region));
  var next=ordered.DistinctBy(l=>l.Signature).Take(2).ToArray();
  standby.Clear();standby.AddRange(next);
  return next;
 }
 internal IEnumerable<Line> BackupSlots(DateTime now){
  var ready=ReadyOrder(now);
  IEnumerable<Line> slots=ready.Concat(Pool.Where(x=>!x.Excluded)
   .OrderByDescending(x=>x.Region==Region).ThenBy(x=>x.IsNotice).ThenBy(x=>x.Q.LastAt));
  var warm=slots.Where(Allowed).DistinctBy(x=>x.Signature).Take(2);
  // Probe a failed user choice and performance challenger without displacing live standbys.
  return warm.Concat(new[]{PreferredBackup,Secondary,PerformanceCandidate}.Where(x=>x!=null&&!x.Excluded&&x.Signature!=(Active??StartupSelection)?.Signature))
   .DistinctBy(x=>x.Signature);
 }
 internal IEnumerable<Line> DueBackups(DateTime now,StrategySettings strategy=null){
  strategy??=new();
  var slots=BackupSlots(now).ToArray();
  foreach(var b in slots.OrderByDescending(b=>b==PreferredBackup)){
   bool primaryBackup=b==PreferredBackup||b==PerformanceCandidate||b==slots[0];
   int seconds=primaryBackup?strategy.Backup1Seconds:strategy.Backup2Seconds;
   if(Paused)seconds=Math.Min(seconds,10);
   if((now-b.Q.LastAt).TotalSeconds>=seconds)yield return b;
  }
 }
 internal IEnumerable<Line> Eligible(DateTime now){
  var allowed=Pool.Where(Allowed);
  var regional=allowed.Where(x=>x.Region==Region);
  return Region!=""&&regional.Any(x=>x.ProbeEpoch==Epoch&&x.Available(now))?regional:allowed;
 }
 public DateTime Retry;

 public bool Changing;
}
partial class Engine:IDisposable {
 bool resumeRequested;
 public Action SelectionChanged;
 public Action<Line,int> Sampled;
 static readonly StrategySettings DefaultStrategy=new();
 internal StrategySettings Strategy=>Pref.Strategy??DefaultStrategy;
 bool online=true;
 int networkEpoch,strategyRevision;
 internal bool StrategyOnline=>CheckOnline();
 int ParallelLimit=>Math.Clamp(Pref.Parallel,2,24);
 int TotalLimit=>ParallelLimit+3;
 public int Revision,Peak, Completed;
 public int Pending=>pending;
 readonly Queue<Line> queue=new();
 readonly HashSet<Line> queued=new();
 public int Remaining=>queued.Count+pending;
 bool rescan;
 public bool Scanning=>rescan;
 public void Remember(Pref p){
  foreach(var r in Routes)if(r.Active!=null)p.Selections[r.Key]=r.Active.Signature;
  p.Last=Routes[0].Active?.Signature??p.Last;
  var main=Routes[0];
  p.ManualPrimary=main.Pinned?.Signature??"";
  p.Backup=main.PreferredBackup?.Signature??main.MissingFirst;
  p.Backup2=main.Secondary?.Signature??main.MissingSecond;
 }
 public Pref Pref;
 public List<Line> Lines;
 public List<Route> Routes=new();
 public Process Core;
 public string CoreVersion {get;private set;}="";
 async Task ReadVersion(){
  using var timeout=new CancellationTokenSource(1500);
  try{
   var result=await Api.GetFromJsonAsync<JsonElement>("version",timeout.Token);
   if(result.TryGetProperty("version",out var v)&&v.ValueKind==JsonValueKind.String)
    CoreVersion=v.GetString()?.TrimStart('v')??"";
  }catch(Exception ex) when(ex is HttpRequestException or OperationCanceledException or JsonException or ObjectDisposedException or NotSupportedException){
   if(!Closed)Log("无法读取内核版本 · "+ex.GetType().Name);
  }
 }
 public HttpClient Api;
 public int Port,Count;
 public long Up,Down;
 public string TestUrl="https://www.gstatic.com/generate_204";
 public string Alternate="https://cp.cloudflare.com/generate_204";
 public Action<string> Log;
 public bool Dead=>Closed||Core==null||Core.HasExited;
 public bool Closed;
 public DateTime Started=DateTime.UtcNow;
 Engine portOwner;
 static bool PortAvailable(int port){
  try{
   using var tcp=new TcpListener(IPAddress.Loopback,port){ExclusiveAddressUse=true};
   tcp.Start();
   using var udp=new UdpClient(AddressFamily.InterNetwork){ExclusiveAddressUse=true};
   udp.Client.Bind(new IPEndPoint(IPAddress.Loopback,port));
   return true;
  }catch(SocketException){return false;}
 }
  internal static InvalidDataException PortConflict(int port,Exception cause=null)=>
   new($"本地端口 {port} 不可用：TCP 或 UDP 已被占用或被系统保留，请改用其他端口或自动分配",cause);
  internal static void CheckLocalPort(int port,Engine current){
   if(port==0)return;
   if(current?.Port==port&&!current.Dead)return;
   if(!PortAvailable(port))throw PortConflict(port);
  }
 internal static int FreePort(int except=0){
  for(int i=0;i<48;i++){
   int port=RandomNumberGenerator.GetInt32(16000,48000);
   if(port==except)continue;
   if(PortAvailable(port))return port;
  }
  throw new InvalidDataException("找不到可同时监听 TCP 和 UDP 的本机端口");
 }
 internal static string CoreFile=>Path.Combine(AppContext.BaseDirectory,"mihomo.exe");
 static string FileDigest(Stream input){
  using var sha=SHA256.Create();
  return Convert.ToHexString(sha.ComputeHash(input));
 }
 static string CheckInput(Stream input){
  var hash=FileDigest(input);
  if(!typeof(Engine).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Any(a=>a.Key=="InputHash"&&a.Value==hash))
   throw new InvalidDataException("内核或地理数据库校验失败，请重新安装。");
  input.Position=0;return hash;
 }
 static void PrepareFiles(){
  if(!File.Exists(CoreFile))throw new InvalidDataException("安装目录缺少内核，请重新安装。");
  using(var core=File.OpenRead(CoreFile))CheckInput(core);
  const string name="Country.mmdb";
  var path=Store.FileOf(name);
  using var source=File.OpenRead(Path.Combine(AppContext.BaseDirectory,name));
  var expected=CheckInput(source);
  if(File.Exists(path)){
   using var old=File.OpenRead(path);
   if(old.Length==source.Length&&FileDigest(old)==expected)return;
   source.Position=0;
  }
  var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
  try{
   using(var dest=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))source.CopyTo(dest);
   File.SetLastWriteTimeUtc(tmp,File.GetLastWriteTimeUtc(source.Name));
   File.Move(tmp,path,true);
  }finally{if(File.Exists(tmp))File.Delete(tmp);}
 }
 public readonly string WebPolicy,ApiPolicy;
 public string RouteLabel(string policy)=>policy switch{
  "DIRECT"=>"直连","REJECT"=>"拦截",_=>Routes.FirstOrDefault(r=>r.Key==policy)?.Active?.Name??"等待线路"
 };
 public Engine(Pref pref,Action<string> log){
  WebPolicy=UserRule.Policy(pref,"claude.ai");ApiPolicy=UserRule.Policy(pref,"api.anthropic.com");
  Pref=pref;Log=log;
  pref.Strategy=(pref.Strategy??DefaultStrategy).Validate();
  Lines=Line.Build(pref);
  var usable=Lines.Where(x=>!x.Excluded).ToList();
  if(usable.Count==0)throw new InvalidDataException("没有可用候选，请减少过滤条件");
  void Group(string key,string area){
   var list=usable.Where(x=>area==""||x.Region==area).ToList();
   if(list.Count==0&&pref.Strict)throw new InvalidDataException(key+" 指定地区没有节点");
   Routes.Add(new(key,area,pref.Strict?list:usable){Settings=Strategy});
  }
  Group("MAIN",pref.Region);
  if(!pref.Global&&pref.Google!="")Group("GOOGLE",pref.Google);
  if(!pref.Global&&pref.AI!="")Group("AI",pref.AI);
 }
 public async Task Start(Engine previous=null){
  int requested=Strategy.Port;
  CheckLocalPort(requested,previous);
  if(requested!=0&&previous?.Port==requested&&!previous.Dead)portOwner=previous;
   Directory.CreateDirectory(Store.Root);
   await Task.Run(PrepareFiles);
   if(Closed)throw new OperationCanceledException();
   for(int attempt=0;attempt<3;attempt++){
    if(await StartAttempt()){
     if(Closed)throw new OperationCanceledException();
     if(portOwner!=null)Port=requested;
     return;
   }
   if(Closed)throw new OperationCanceledException();
   Api?.Dispose();
   if(!Core.HasExited){Core.Kill();Core.WaitForExit(1200);}
   Core.Dispose();Core=null;
   if(requested!=0&&portOwner==null)throw PortConflict(requested);
   if(attempt<2)Log("端口未就绪，更换本机端口重试");
  }
  throw new InvalidDataException("内核未能监听本机端口，已保留原配置");
 }
 internal void VerifyPortHandoff(Engine previous){
  if(Dead||portOwner!=null&&(previous!=portOwner||portOwner.Dead||portOwner.Port!=Port))
   throw new InvalidDataException("候选内核或原端口已失效，未提交新配置");
 }
 async Task SetMixedPort(int port){
  using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(4));
  using var reply=await Api.PatchAsJsonAsync("configs",new Map{["mixed-port"]=port},timeout.Token);
  reply.EnsureSuccessStatusCode();
  var config=await Api.GetFromJsonAsync<JsonElement>("configs",timeout.Token);
  if(config.GetProperty("mixed-port").GetInt32()!=port)throw new IOException("内核监听端口不一致");
  if(port!=0){
   using var tcp=new TcpClient();
   await tcp.ConnectAsync(IPAddress.Loopback,port,timeout.Token);
  }
 }
 // Keep process attribution and SOCKS5 UDP by letting Mihomo own the listener.
 // Change listeners only after the staged worker has passed the route checks.
 internal async Task CommitPortHandoff(Engine previous,Action commit=null){
  VerifyPortHandoff(previous);
  if(portOwner==null){commit?.Invoke();return;}
  try{
   await previous.SetMixedPort(0);
   await SetMixedPort(Port);
   commit?.Invoke();
   portOwner=null;
  }catch(Exception error){
   Dispose();
   try{await previous.SetMixedPort(Port);}
   catch(Exception restore){throw new InvalidDataException("端口交接失败，原监听恢复失败，请检查端口占用",new AggregateException(error,restore));}
   throw new InvalidDataException("端口交接失败，已恢复原监听",error);
  }
 }
 async Task<bool> StartAttempt(){
  Port=Strategy.Port!=0&&portOwner==null?Strategy.Port:FreePort();
  int apiPort=FreePort(Port);
  string secret=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
  var rules=BuildRules(Pref);
  var cfg=new Map{["unified-delay"]=true,["mixed-port"]=Port,["bind-address"]="127.0.0.1",["allow-lan"]=false,["external-controller"]="127.0.0.1:"+apiPort,["secret"]=secret,["mode"]="rule",["log-level"]="error",["profile"]=new Map{["store-selected"]=false},["proxies"]=Lines.Where(x=>!x.Excluded).Select(x=>x.Def),["proxy-groups"]=Routes.Select(r=>new{name=r.Key,type="select",proxies=r.Pool.Select(x=>x.Id).Append("REJECT")}),["rules"]=rules};
  cfg["tun"]=TunConfig(false);
  cfg["ipv6"]=true;
  if(Strategy.KeepAliveSeconds>0){
   cfg["keep-alive-interval"]=Strategy.KeepAliveSeconds;
   cfg["keep-alive-idle"]=Strategy.KeepAliveSeconds;
  }
  var dns=Strategy.NameServers().Select(x=>IPAddress.TryParse(x,out var address)&&address.AddressFamily==AddressFamily.InterNetworkV6
   ?$"[{address}]":x).ToArray();
  if(PrepareTun||dns.Length>0){
   cfg["dns"]=new Map{["enable"]=true,["cache-algorithm"]="arc",["enhanced-mode"]=PrepareTun?"fake-ip":"redir-host",["ipv6"]=true,["fake-ip-range"]="198.18.0.1/16",
    ["nameserver"]=dns.Length>0?dns:new[]{"https://1.1.1.1/dns-query","https://1.0.0.1/dns-query"},
    ["proxy-server-nameserver"]=dns.Length>0?dns:new[]{"1.1.1.1","1.0.0.1"}};
  }
  ConfigureChecks(cfg,rules,apiPort);
  string payload=JsonSerializer.Serialize(cfg);
  Core=new Process{StartInfo=new ProcessStartInfo(CoreFile,"-d \""+Store.Root+"\" -f -"){UseShellExecute=false,WorkingDirectory=Store.Root,CreateNoWindow=true,RedirectStandardInput=true,StandardInputEncoding=new UTF8Encoding(false),RedirectStandardOutput=true,RedirectStandardError=true}};
  Core.Start();Job.Bind(Core);
  Core.BeginOutputReadLine();Core.BeginErrorReadLine();
  await Core.StandardInput.WriteAsync(payload);
  Core.StandardInput.Close();
  Api=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=new Uri("http://127.0.0.1:"+apiPort+"/"),Timeout=TimeSpan.FromSeconds(10)};
  Api.DefaultRequestHeaders.Authorization=new("Bearer",secret);
  var elapsed=Stopwatch.StartNew();
  await Task.Delay(180);
  while(elapsed.Elapsed<TimeSpan.FromSeconds(5)){
   if(Closed||Dead)break;
   using var limit=new CancellationTokenSource(650);
   try{
    using var tcp=new TcpClient();await tcp.ConnectAsync(IPAddress.Loopback,Port,limit.Token);
    using var resp=await Api.GetAsync("configs",limit.Token);
    if(resp.IsSuccessStatusCode){
     var config=await resp.Content.ReadFromJsonAsync<JsonElement>(cancellationToken:limit.Token);
     if(config.TryGetProperty("mixed-port",out var actual)&&actual.GetInt32()==Port){_=ReadVersion();return true;}
    }
   }catch(Exception e) when(e is HttpRequestException or SocketException or OperationCanceledException){}
   await Task.Delay(100);
  }
  return false;
 }
 bool CheckOnline(){
  bool available=NetworkInterface.GetIsNetworkAvailable();
  if(available&&TunOn)available=NetworkInterface.GetAllNetworkInterfaces().Any(n=>n.Name!=DeviceName
   &&n.OperationalStatus==OperationalStatus.Up&&n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel));
  if(online==available)return available;
  online=available;
  if(!online){
   ResetNetwork();
  }
  return online;
 }
 internal void ResetNetwork(){
  networkEpoch++;
  CancelBenchmark();
  foreach(var line in Lines)line.Bench.Clear();
  foreach(var r in Routes){r.Epoch=networkEpoch;r.PerformanceCandidate=null;r.Policy.ResetImprovement();}
  foreach(var l in Lines){l.Q.ResetFailureStreak();l.Due=DateTime.MinValue;if(l.Track.LastFailure!=default)l.Track.RecoveredCount=0;}
 }
 int OrdinaryDelay(Line l)=>l.Q.Failures==0?Strategy.OrdinarySeconds:Math.Min(Strategy.OrdinarySeconds,120*Math.Clamp(l.Q.Failures,1,15));
 internal void UpdateStrategy(Pref p){
  var old=Strategy;
  Pref=p;
  if(old==Strategy)return;
  strategyRevision++;
  CancelBenchmark();
  foreach(var r in Routes){r.Settings=Strategy;r.Policy.Protect(r.SelectedAt,Strategy.ProtectionMinutes);}
  foreach(var l in Lines)l.Track.Configure(Strategy);
  foreach(var r in Routes){r.PerformanceCandidate=null;r.Policy.ResetImprovement();}
  foreach(var l in Lines){
   if(old.TestUrl!=Strategy.TestUrl||old.AlternateUrl!=Strategy.AlternateUrl){
    l.Q=new();l.Bench.Clear();
    l.Due=DateTime.MinValue;
   }else if(l.Due!=DateTime.MinValue&&l.Q.LastAt!=default){
    l.Due=l.Q.LastAt.AddSeconds(OrdinaryDelay(l));
   }
  }
 }
 async Task<int> Measure(Line l,string url,int seconds,CancellationToken cancel=default){
  try{
   int limit=seconds*1000;
   using var time=CancellationTokenSource.CreateLinkedTokenSource(checkStop.Token,cancel);time.CancelAfter(limit+500);
   using var resp=await Api.GetAsync("proxies/"+l.Id+"/delay?timeout="+limit+"&expected=204&url="+Uri.EscapeDataString(url),time.Token);
   if(!resp.IsSuccessStatusCode)return 0;
   var json=await resp.Content.ReadFromJsonAsync<JsonElement>(cancellationToken:time.Token);
   return json.ValueKind==JsonValueKind.Object&&json.TryGetProperty("delay",out var delay)
    &&delay.ValueKind==JsonValueKind.Number&&delay.TryGetInt32(out int ms)?ms:0;
  }catch(Exception e) when(e is HttpRequestException or OperationCanceledException or JsonException or ObjectDisposedException){return 0;}
 }
 public async Task Probe(Line l,bool alternate=false){
  if(l.Testing||Closed||!CheckOnline())return;
  l.Testing=true;
  try{await ProbeCore(l,alternate);}finally{l.Testing=false;}
 }
 async Task<bool> ProbeCore(Line l,bool alternate,bool verify=false){
  if(Closed||!CheckOnline())return false;
  int epoch=networkEpoch,revision=strategyRevision;
  bool Current()=>!Closed&&CheckOnline()&&epoch==networkEpoch&&revision==strategyRevision;
  var strategy=Strategy;
  bool custom=strategy.TestUrl!="";
  bool primary=Routes.Any(r=>r.Active==l||r.StartupSelection==l);
  string url=custom?strategy.TestUrl:alternate?Alternate:TestUrl;
  int ms=await Measure(l,url,primary||alternate||verify?strategy.MainTimeoutSeconds:Math.Clamp(Pref.TimeoutSeconds,2,8));
  var fallback=strategy.AlternateUrl!=""?strategy.AlternateUrl:custom?"":Alternate;
  if(ms<=0&&Current()&&!alternate&&fallback!=""&&fallback!=url
   &&(verify||primary||Routes.Any(r=>r.Active==null||r.PreferredBackup==l||r.Secondary==l)||l.Q.LastAt!=default))
   ms=await Measure(l,fallback,strategy.MainTimeoutSeconds);
  if(!Current())return false;
  ms=Math.Max(0,ms);
  var now=DateTime.UtcNow;
  Completed++;
  l.ProbeEpoch=epoch;
  l.Q.Add(ms,now);
  if(rescan)ObserveBatch(ms>0);
  l.Track.Sample(ms,now);
  if(l.Track.LastFailure!=default&&l.Track.Recovered(now))l.Track.Release();
  l.Due=now.AddSeconds(OrdinaryDelay(l));
  Sampled?.Invoke(l,ms);
  return ms>0;
 }
 public async Task Manual(Line l,bool backup,bool second=false){
  var r=Routes[0];
  if(Closed||Api==null)throw new InvalidDataException("线路引擎尚未启动或已关闭");
  if(l==null||!Lines.Contains(l)||l.Excluded)throw new InvalidDataException("该线路不存在或已被过滤");
  if(!r.Pool.Contains(l))throw new InvalidDataException("该线路不符合主线路地区策略");
  if(backup&&l.Signature==(second?r.PreferredBackup:r.Secondary)?.Signature)throw new InvalidDataException("两个备用位置不能使用同一节点");
  if(backup&&Strategy.SameRegion&&r.Active!=null&&(r.Active.Region=="其他"||l.Region!=r.Active.Region))throw new InvalidDataException("备用线路必须与主线同地区");
  if(backup&&l.Signature==r.Active?.Signature)throw new InvalidDataException("备用线路不能与当前主线路同签名");
  if(r.Changing||l.Testing||pending>=TotalLimit)throw new InvalidDataException("正在检测或切换线路，请稍后重试");

  r.Changing=true;
  l.Testing=true;
  resumeRequested=false;
  try{
   bool passed=await ProbeCore(l,false,true);
   if(Closed)throw new InvalidDataException("线路引擎已关闭");
   if(!CheckOnline())throw new InvalidDataException("本机网络不可用，线路探测已暂停");
   if(!passed||l.Excluded)throw new InvalidDataException("线路探测失败，无法手动选择");
   if(backup){
    if(second){r.Secondary=l;r.MissingSecond="";}
    else{r.PreferredBackup=l;r.MissingFirst="";}
    return;
   }

   bool changed=r.Active!=l||r.Paused;
   if(changed)await Select(r,l,true);
   if(Closed)throw new InvalidDataException("线路引擎已关闭");
   if(!resumeRequested)r.Pinned=l;

  }catch(Exception e) when(e is HttpRequestException or OperationCanceledException or JsonException or ObjectDisposedException){
   throw new InvalidDataException("内核未能完成线路切换",e);
  }finally{
   l.Testing=false;
   r.Changing=false;
  }
 }
 public void ResumeAuto(){
  resumeRequested=true;
  Routes[0].Pinned=null;
 }
 public async Task Select(Route r,Line line,bool manual=false){
  await SwitchGroup(r,line.Id);
  if(Closed)return;
  r.Paused=false;
  CompleteSelection(r,line,manual);
 }
 async Task SwitchGroup(Route r,string target){
  using var resp=await Api.PutAsJsonAsync("proxies/"+r.Key,new{name=target});
  resp.EnsureSuccessStatusCode();
  var actual=await Api.GetFromJsonAsync<JsonElement>("proxies/"+r.Key);
  if(actual.ValueKind!=JsonValueKind.Object||!actual.TryGetProperty("now",out var selected)
   ||selected.ValueKind!=JsonValueKind.String||selected.GetString()!=target)throw new InvalidDataException("内核未确认线路选择");
 }
 void CompleteSelection(Route r,Line line,bool manual){
   var previous=r.Active??r.StartupSelection;
   string reason=manual?"手动选择":previous==null||previous==line?"初选":previous.Q.Failures>=Strategy.FailoverFailures
    ?$"连续 {previous.Q.Failures} 次探测失败，已切换":Strategy.Mode=="performance"?"性能改善切换":"选定线路";
  r.SelectedAt=DateTime.UtcNow;
  if(!manual&&previous!=null&&previous!=line&&previous.Q.Failures>=Strategy.FailoverFailures)
   previous.Track.Quarantine(r.SelectedAt,Strategy);
  if(manual||line.Track.Recovered(r.SelectedAt))line.Track.Release();
  Revision++;r.Active=line;
  r.StartupSelection=null;
  r.PerformanceCandidate=null;
   r.Policy.Selected(DateTime.UtcNow,Strategy.ProtectionMinutes);
  if(r.Pinned!=null&&r.Pinned!=line)r.Pinned=null;
  if(r.PreferredBackup?.Signature==line.Signature)r.PreferredBackup=!manual&&previous!=line?previous:null;
  if(r.Secondary?.Signature==line.Signature)r.Secondary=!manual&&previous!=line?previous:null;
  SelectionChanged?.Invoke();
  Log((r.Key=="MAIN"?"主线路":r.Key)+"  "+reason+" → "+line.Name+"  ·  "+line.Q.LastMs+" ms");
 }
 public async Task Warm(){
  Line Saved(Route r){
   var sig=Pref.Selections.GetValueOrDefault(r.Key,r.Key=="MAIN"?Pref.Last:"");
   return r.Pool.Where(x=>x.Signature==sig).OrderBy(x=>x.IsNotice).FirstOrDefault();
  }
   foreach(var r in Routes){
    r.StartupSelection=Saved(r);
    if(r.StartupSelection==null&&(Strategy.Mode=="manual"||Strategy.SameRegion||Strategy.StopOnExhaustion)
     &&Pref.Selections.GetValueOrDefault(r.Key,r.Key=="MAIN"?Pref.Last:"")!="")
     throw new InvalidDataException("已固定线路缺失或被过滤，请先手动更换线路或放宽限制");
   }
   if(Routes[0].StartupSelection?.Signature==Pref.ManualPrimary)Routes[0].Pinned=Routes[0].StartupSelection;
   var previous=Routes.Select(r=>r.StartupSelection).Where(x=>x!=null).Distinct().ToList();
   var priorBackup=Routes[0].Pool.FirstOrDefault(x=>x.Signature==Pref.Backup);
   Routes[0].PreferredBackup=priorBackup;
   Routes[0].Secondary=Routes[0].Pool.FirstOrDefault(x=>x.Signature==Pref.Backup2&&x.Signature!=Pref.Backup);
   if(priorBackup==null)Routes[0].MissingFirst=Pref.Backup;
   if(Routes[0].Secondary==null)Routes[0].MissingSecond=Pref.Backup2;
  var initial=previous.Concat(Routes.SelectMany(r=>r.Pool.OrderByDescending(l=>l.Region==r.Region)
   .ThenBy(l=>l.IsNotice).DistinctBy(x=>x.Signature).Take(3)))
   .Concat(Lines.Where(l=>!l.Excluded&&!l.IsNotice).DistinctBy(x=>x.Region))
   .Concat(Lines.Where(l=>!l.Excluded).OrderBy(l=>l.IsNotice)).Distinct().Take(36).ToList();
  if(priorBackup!=null&&!previous.Contains(priorBackup)){initial.Remove(priorBackup);initial.Insert(previous.Count,priorBackup);}
  var second=Routes[0].Secondary;
  if(second!=null&&!previous.Contains(second)){initial.Remove(second);initial.Insert(Math.Min(initial.Count,previous.Count+1),second);}
  var watch=Stopwatch.StartNew();
  var running=new List<Task>();
  int pos=0;
  while(!Closed){
   while(pos<initial.Count&&running.Count<ParallelLimit)running.Add(Probe(initial[pos++]));
   Peak=Math.Max(Peak,running.Count);
   if(running.Count==0)break;
   await Task.WhenAny(running);
   foreach(var t in running.Where(t=>t.IsCompleted).ToArray()){await t;running.Remove(t);}
   if(previous.Any(x=>x.Testing))continue;
    if(Routes.All(r=>r.StartupSelection?.Q.Ready(DateTime.UtcNow)==true||r.Ranked.Any(x=>x.Region==r.Region||r.Region==""))){
    if(watch.ElapsedMilliseconds<1000&&running.Count>0&&Completed<4)continue;
    break;
   }
   if(watch.Elapsed.TotalSeconds>=9)break;
  }
  if(Closed)throw new OperationCanceledException();
  // A saved selection is allowed the same recovery attempts as a live route.
   if(Strategy.Mode!="manual")await Task.WhenAll(previous.Select(async l=>{
    while(!Closed&&CheckOnline()&&l.Q.Failures>0&&l.Q.Failures<Strategy.FailoverFailures){
     long sample=l.Q.SampleCount;
     await Task.Delay(400);
     await Probe(l);
     if(l.Q.SampleCount==sample)break;
    }
   }));
   if(Closed)throw new OperationCanceledException();
   foreach(var r in Routes){
    if(r.StartupSelection!=null&&Strategy.Mode=="manual")await Select(r,r.StartupSelection);
    else await Decide(r);
   }
  // Warm probes already in flight keep their slots. Tick fills freed slots.
 }
 public async Task Decide(Route r){
  if(r.Changing||Closed||DateTime.UtcNow<r.Retry||!CheckOnline())return;
  r.Changing=true;
  try{
    var a=r.Active;
    var now=DateTime.UtcNow;
    if(a==null){
     var saved=r.StartupSelection;
     if(saved!=null){
      if(Strategy.Mode=="manual"||saved.ProbeEpoch==networkEpoch&&saved.Q.Ready(now)){
       await Select(r,saved);
       return;
      }
      if(saved.Testing||saved.ProbeEpoch!=networkEpoch||saved.Q.Failures<Strategy.FailoverFailures)return;
      }
      var ready=r.Eligible(now).Where(l=>l.Signature!=saved?.Signature&&l.ProbeEpoch==networkEpoch&&l.Available(now)).ToList();
      var preferred=ready.Contains(r.PreferredBackup)?r.PreferredBackup:r.Secondary;
      if(saved!=null&&ready.Contains(preferred)){
       if(preferred.Testing||pending>=TotalLimit)return;
       ready.RemoveAll(l=>l.Signature==preferred.Signature);
       if(await VerifyBackup(r,preferred)){
        if(StartupFailed())await Select(r,preferred);
        return;
       }
       if(!StartupFailed())return;
      }
      if(ready.Any(x=>!x.IsNotice))ready.RemoveAll(x=>x.IsNotice);
      var id=ready.OrderByDescending(x=>x.Merit).ThenBy(x=>x.Id,StringComparer.Ordinal).FirstOrDefault()?.Id;
      if(id==null&&saved!=null&&Strategy.StopOnExhaustion&&StartupFailed()){
       await PauseGroup(r,saved);return;
      }
      if(id!=null){
       var pick=ready.First(x=>x.Id==id);
       if(saved==null||await VerifyBackup(r,pick)&&StartupFailed())await Select(r,pick);
      }
      return;

      bool StartupFailed()=>!Closed&&CheckOnline()&&Strategy.Mode!="manual"&&!saved.Testing
       &&saved.ProbeEpoch==networkEpoch&&saved.Q.Failures>=Strategy.FailoverFailures;
    }
    if(a.ProbeEpoch!=networkEpoch)return;
    if(r.Paused){
     if(a.Testing)return;
     if(a.Q.Ready(now)&&a.Q.ConsecutiveSuccesses>=Strategy.RecoverySuccesses){
      await Select(r,a);Log("原线路复核通过，已恢复该组流量");return;
     }
     if(Strategy.Mode!="manual"){
      var spare=r.ReadyOrder(now).FirstOrDefault();
      if(spare!=null&&!spare.Testing&&spare.Q.ConsecutiveSuccesses>=Strategy.RecoverySuccesses&&await VerifyBackup(r,spare))await Select(r,spare);
     }
     return;
    }
    if(Strategy.Mode=="manual")return;
    if(a.Testing)return;
    int needed=Strategy.FailoverFailures;
    int revision=strategyRevision,epoch=networkEpoch;
    bool Current()=>!Closed&&CheckOnline()&&epoch==networkEpoch&&revision==strategyRevision&&r.Active==a&&!a.Testing;
    bool Failed()=>Current()&&a.Q.Failures>=needed&&a.Q.LastAt>=DateTime.UtcNow.AddMinutes(-2);
    if(a.Q.Failures<needed){
     if(Strategy.Mode!="performance"||r.Pinned!=null||a.Q.Failures!=0||now<r.SelectedAt.AddMinutes(Strategy.ProtectionMinutes)){
      r.PerformanceCandidate=null;
      r.Policy.ResetImprovement();
      return;
     }
     var candidate=ReadyBackups(r,a,now).Where(l=>!l.IsNotice&&l.Track.Score!=null&&a.Track.Score!=null&&l.Merit>a.Merit)
      .OrderByDescending(l=>l.Merit).ThenBy(l=>l.Q.LastMs).FirstOrDefault();
     r.PerformanceCandidate=candidate;
     if(!r.Policy.Improved(a.Q,candidate?.Q,now)||candidate.Testing||pending>=TotalLimit)return;
     r.Policy.ResetImprovement();
     if(await VerifyBackup(r,candidate)&&Current()&&candidate.Merit>a.Merit&&Policy.Faster(a.Q,candidate.Q,DateTime.UtcNow))await Select(r,candidate);
     return;
    }
    r.PerformanceCandidate=null;
    r.Policy.ResetImprovement();
    if(!Failed())return;
    var tried=new HashSet<string>();
    var first=r.PreferredBackup;
    if(first!=null&&first.Track.Recovered(now)&&first.Signature!=a.Signature&&r.Eligible(now).Contains(first)
     &&(first.Testing||first.Q.LastMs>0||(now-first.Q.LastAt).TotalSeconds>=Strategy.Backup1Seconds)){
     if(first.Testing||pending>=TotalLimit)return;
     tried.Add(first.Signature);
     if(await VerifyBackup(r,first)&&Failed()){await Select(r,first);return;}
    }
    while(tried.Count<2&&Failed()&&pending<TotalLimit){
     var at=DateTime.UtcNow;
     var pick=r.ReadyOrder(at).FirstOrDefault(x=>!tried.Contains(x.Signature)&&r.Eligible(at).Contains(x));
     if(pick==null)break;
     if(pick.Testing)return;
     tried.Add(pick.Signature);
     if(await VerifyBackup(r,pick)&&Failed()){await Select(r,pick);return;}
    }
    if(Strategy.StopOnExhaustion&&Failed()&&pending<TotalLimit&&!r.ReadyOrder(DateTime.UtcNow).Any())
     await PauseGroup(r,a);
   }finally{r.Changing=false;}
 }
 async Task PauseGroup(Route r,Line a){
  await SwitchGroup(r,"REJECT");
  if(Closed)return;
  r.Active=a;r.StartupSelection=null;r.Paused=true;Revision++;
  Log(r.Key+" 备用耗尽，已暂停该组新连接，后台继续复测");
 }
 IEnumerable<Line> ReadyBackups(Route r,Line active,DateTime now)=>r.Eligible(now)
  .Where(l=>l.Signature!=active.Signature&&l.ProbeEpoch==networkEpoch&&l.Available(now));
 async Task<bool> VerifyBackup(Route r,Line pick){
  if(pick.Testing||pending>=TotalLimit)return false;
  pick.Testing=true;
  try{
   return await ProbeCore(pick,false,true)&&r.Eligible(DateTime.UtcNow).Contains(pick);
  }finally{pick.Testing=false;}
 }
 int pending=>Lines.Count(x=>x.Testing);
 public int Rescan(HashSet<string> ids=null){
  if(Closed||Dead||rescan)throw new InvalidDataException("内核不可用或正在检测");
  var targets=Lines.Where(l=>!l.Excluded&&(ids==null||ids.Contains(l.Id))).ToArray();
  if(targets.Length==0)throw new InvalidDataException("没有符合条件的可测线路");
  if(ids==null)BeginChecks();
  batchLimit=ParallelLimit;batchSamples=batchFailures=0;
  rescan=true;
  // Keep existing background jobs behind the explicitly requested batch.
  var waiting=queue.ToArray();
  queue.Clear();queued.Clear();
  foreach(var l in targets)if(!l.Testing){
   l.Due=DateTime.MinValue;
   if(queued.Add(l))queue.Enqueue(l);
  }
  foreach(var l in waiting)if(queued.Add(l))queue.Enqueue(l);
  Tick();
  return targets.Length;
 }
 public void Tick(){
  if(Closed||Dead||!CheckOnline())return;
  var now=DateTime.UtcNow;
  foreach(var r in Routes)Consider(r);
  var primary=Routes.Select(r=>r.Active??r.StartupSelection).Where(l=>l!=null).ToHashSet();
  var backup=Routes.SelectMany(r=>r.BackupSlots(now)).ToHashSet();
  foreach(var r in Routes){
   var a=r.Active??r.StartupSelection;
   if(!r.Changing&&a!=null&&!a.Testing&&pending<TotalLimit&&(a.Due==DateTime.MinValue||a.ProbeEpoch!=networkEpoch||
      (now-a.Q.LastAt).TotalSeconds>=(r.Paused?5:a.Q.Failures>0?Math.Min(15,a.Q.Failures+1):Pref.Interval)))Run(a);
   }
  foreach(var l in Routes.SelectMany(r=>r.DueBackups(now,Strategy)).Distinct().ToArray()){
   if(!primary.Contains(l)&&!l.Testing&&pending<TotalLimit)Run(l);
  }
  if(Routes.Any(r=>r.Active==null||Strategy.Mode!="manual"&&r.Active.Q.Failures>=Math.Max(1,Strategy.FailoverFailures-1))
   &&!Routes.All(r=>r.Backups.Any()))
   foreach(var l in Lines.Where(l=>!primary.Contains(l)&&!backup.Contains(l)&&!l.Excluded&&!l.Testing&&(now-l.Q.LastAt).TotalSeconds>=Strategy.Backup1Seconds)
    .OrderBy(l=>l.Q.LastAt).Take(4))l.Due=DateTime.MinValue;
  foreach(var l in Lines.Where(x=>!x.Excluded&&x.Track.LastFailure!=default&&!primary.Contains(x)&&!x.Testing&&
    (now-x.Q.LastAt).TotalSeconds>=Math.Max(10,Strategy.Backup1Seconds)).Take(4))l.Due=DateTime.MinValue;
  foreach(var l in Lines.Where(x=>!primary.Contains(x)&&!backup.Contains(x)&&!x.Excluded&&!x.Testing&&x.Due<=now).OrderBy(l=>l.Due)){
   if(queued.Add(l))queue.Enqueue(l);
  }
  Pump();
 }
 int batchLimit=12,batchSamples,batchFailures;
 void ObserveBatch(bool success){
  if(!success)batchFailures++;
  if(++batchSamples<Math.Max(4,batchLimit))return;
  if(batchFailures*3>=batchSamples)batchLimit=Math.Max(2,batchLimit/2);
  else if(batchFailures==0)batchLimit=Math.Min(ParallelLimit,batchLimit+2);
  batchSamples=batchFailures=0;
 }
 bool pumping;
 void Pump(){
  if(Closed||pumping||queue.Count==0||!CheckOnline()){
   if(Remaining==0)rescan=false;
   return;
  }
  pumping=true;
  try{
   while(queue.Count>0&&pending<(rescan?Math.Min(batchLimit,ParallelLimit):Math.Min(ParallelLimit,Strategy.BackgroundParallel))){
    var l=queue.Dequeue();queued.Remove(l);
    if(l.Excluded||l.Testing||l.Due>DateTime.UtcNow)continue;
    if(l.Due!=DateTime.MinValue&&Routes.Any(r=>r.Active==l||r.StartupSelection==l))continue;
    if(Routes.Any(r=>r.Changing&&(r.Active==l||r.StartupSelection==l)))continue;
    Run(l);
   }
  }finally{pumping=false;if(Remaining==0)rescan=false;}
 }
 async void Run(Line l){
  try{var t=Probe(l);Peak=Math.Max(Peak,pending);await t;}
  catch(Exception e){if(!Closed)Log("检测异常 "+e.GetType().Name);}
  finally{Pump();}
 }
 async void Consider(Route r){
  try{await Decide(r);}catch(Exception e){if(!Closed){r.Retry=DateTime.UtcNow.AddSeconds(5);Log("切换失败 "+e.GetType().Name);}}
 }
 public async Task Traffic(){
  var root=await Api.GetFromJsonAsync<JsonElement>("connections");
  var connections=root.GetProperty("connections");
  Count=connections.ValueKind==JsonValueKind.Array?connections.GetArrayLength():0;Up=root.GetProperty("uploadTotal").GetInt64();Down=root.GetProperty("downloadTotal").GetInt64();
 }
  public void Dispose(){
   if(Closed)return;
   checkStop.Cancel();TunOn=false;Closed=true;Api?.Dispose();
   portOwner=null;
    if(Core!=null){try{if(!Core.HasExited){Core.Kill();Core.WaitForExit(1500);}}catch(InvalidOperationException){}Core.Dispose();}
 }
}
static class Job{
 [DllImport("kernel32.dll")]static extern IntPtr CreateJobObject(IntPtr a,string b);
 [DllImport("kernel32.dll")]static extern bool SetInformationJobObject(IntPtr h,int info,IntPtr data,int length);
 [DllImport("kernel32.dll")]static extern bool AssignProcessToJobObject(IntPtr h,IntPtr process);
 static IntPtr handle;
 public static void Bind(Process p){
  if(handle==IntPtr.Zero){
   handle=CreateJobObject(IntPtr.Zero,null);
   var data=new byte[144];data[1+16]=32;
   var ptr=Marshal.AllocHGlobal(data.Length);
   try{Marshal.Copy(data,0,ptr,data.Length);if(!SetInformationJobObject(handle,9,ptr,data.Length))throw new InvalidDataException("无法创建内核进程组");}finally{Marshal.FreeHGlobal(ptr);}
  }
  if(!AssignProcessToJobObject(handle,p.Handle))throw new InvalidDataException("无法托管内核进程");
 }
}
