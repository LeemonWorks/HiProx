using System.Net.Sockets;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;

class Route(string key,string region,List<Line> pool){
 public string Key=key,Region=region;
 public List<Line> Pool=pool;
 public Line Active;
 public DateTime SelectedAt;
 public readonly Policy Policy=new();
 public Line Pinned, PreferredBackup,Secondary;
  public bool Paused;
  internal bool SelectorUncertain;
 public string MissingFirst="",MissingSecond="";
 public StrategySettings Settings=new();
  internal bool Fixed=>Pinned!=null||Settings.Mode=="manual";
 public bool Allowed(Line line){
   var origin=Active;
  if(line.Excluded||line.Signature==origin?.Signature)return false;
  if(Settings.SameRegion&&origin!=null&&(origin.Region=="其他"||line.Region!=origin.Region))return false;
  if(Settings.StopOnExhaustion&&Key=="MAIN"&&origin!=null&&line!=PreferredBackup&&line!=Secondary)return false;
  return true;
 }
 // Keep healthy standbys in promotion order. Score only fills open slots.
 readonly List<Line> standby=new(2);
 internal int Epoch;
 public IEnumerable<Line> Backups=>ReadyOrder(DateTime.UtcNow);
 internal Line[] ReadyOrder(DateTime now){

  bool Ready(Line l)=>l!=null&&Allowed(l)&&l.ProbeEpoch==Epoch&&l.Available(now);
  standby.RemoveAll(l=>!Ready(l));
  var preferred=Ready(PreferredBackup)?PreferredBackup:null;
  if(Secondary==null&&standby.Count==2&&(Region==""||standby.All(x=>x.Region==Region))&&(preferred==null||standby[0]==preferred))return standby.ToArray();
   var ranked=Pool.Where(Ready).OrderBy(l=>l.IsNotice).ThenBy(l=>l.Diversity(Active))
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
   return warm.Concat(new[]{PreferredBackup,Secondary}.Where(x=>x!=null&&Allowed(x)))
   .DistinctBy(x=>x.Signature);
 }
 internal IEnumerable<Line> DueBackups(DateTime now,StrategySettings strategy=null){
  strategy??=new();
  var slots=BackupSlots(now).ToArray();
  foreach(var b in slots.OrderByDescending(b=>b==PreferredBackup)){
    bool primaryBackup=b==PreferredBackup||b==slots[0];
    int seconds=primaryBackup?strategy.Backup1Seconds:strategy.Backup2Seconds;
    if(Paused)seconds=Math.Min(seconds,10);
    else if(b.Q.Failures>0)seconds=Math.Min(120,seconds*Math.Min(4,b.Q.Failures));
    else if(b.Q.ConsecutiveSuccesses>=3)seconds=Math.Min(80,seconds+seconds/2);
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
  const int RecoveryGraceSeconds=15;
 bool resumeRequested;
 public Action SelectionChanged;
 public Action<Line,int> Sampled;
 static readonly StrategySettings DefaultStrategy=new();
 internal StrategySettings Strategy=>Pref.Strategy??DefaultStrategy;
  bool online=true;
  int networkEpoch,strategyRevision;
  DateTime graceUntil,controllerRetry;
  internal Func<DateTime> UtcNow {get;init;}=()=>DateTime.UtcNow;
  internal Func<bool> NetworkAvailable {get;init;}=NetworkInterface.GetIsNetworkAvailable;
  DateTime Now=>UtcNow();
  readonly ProbeBudget background=new(1);
 internal bool StrategyOnline=>CheckOnline();
 int ParallelLimit=>Math.Clamp(Pref.Parallel,2,24);
 int TotalLimit=>ParallelLimit+3;
 public int Revision,Peak, Completed;
 public int Pending=>pending;
 readonly Queue<Line> queue=new();
  public int Remaining=>queue.Count+pending;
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
 bool HiProxCore=>CoreVersion.StartsWith("HiProx-Core-",StringComparison.Ordinal);
 async Task ReadVersion(){
  using var timeout=new CancellationTokenSource(1500);
  try{
   var result=await Api.GetFromJsonAsync<JsonElement>("version",timeout.Token);
   if(result.TryGetProperty("version",out var v)&&v.ValueKind==JsonValueKind.String)
    CoreVersion=v.GetString()?.TrimStart('v')??"";
  }catch(Exception ex) when(ex is HttpRequestException or OperationCanceledException or JsonException or ObjectDisposedException or NotSupportedException){
   if(!Closed)Log("无法读取内核版本 · "+Shell.ErrorHint(ex));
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
  cfg["tun"]=TunConfig(false,Strategy);
  cfg["ipv6"]=Strategy.IPv6;
  cfg["tcp-concurrent"]=Strategy.TcpConcurrent;
  cfg["find-process-mode"]="strict";
  if(Strategy.KeepAliveSeconds>0)cfg["keep-alive-interval"]=Strategy.KeepAliveSeconds;
  int idle=Strategy.KeepAliveIdle==0?Strategy.KeepAliveSeconds:Strategy.KeepAliveIdle;
  if(idle>0)cfg["keep-alive-idle"]=idle;
  string[] Servers(bool node)=>Strategy.NameServers(node).Select(x=>IPAddress.TryParse(x,out var address)&&address.AddressFamily==AddressFamily.InterNetworkV6
   ?$"[{address}]":x).ToArray();
  var dns=Servers(false);
  var nodes=Servers(true);
  if(PrepareTun||dns.Length>0||nodes.Length>0){
   cfg["dns"]=new Map{["enable"]=true,["cache-algorithm"]="arc",["enhanced-mode"]=PrepareTun?"fake-ip":"redir-host",["ipv6"]=Strategy.IPv6,["fake-ip-range"]="198.18.0.1/16",
    ["nameserver"]=dns.Length>0?dns:PrepareTun?new[]{"https://1.1.1.1/dns-query","https://1.0.0.1/dns-query"}:new[]{"system"},
    ["proxy-server-nameserver"]=nodes.Length>0?nodes:dns.Length>0?dns:new[]{"1.1.1.1","1.0.0.1"}};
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
  bool available=NetworkAvailable();
  if(available&&TunOn)available=NetworkInterface.GetAllNetworkInterfaces().Any(n=>n.Name!=DeviceName
   &&n.OperationalStatus==OperationalStatus.Up&&n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel));
  if(online==available)return available;
  online=available;
  ResetNetwork();
  return online;
 }
  internal void ResetNetwork(){
   CancelBenchmark();
   foreach(var line in Lines)line.Bench.Clear();
   ResetProbeEvidence(Now);
  }
  void ResetProbeEvidence(DateTime now){
   networkEpoch++;
   graceUntil=now.AddSeconds(RecoveryGraceSeconds);
   background.Reset(1);
   foreach(var r in Routes){r.Epoch=networkEpoch;r.Policy.ResetImprovement();}
   foreach(var l in Lines){l.Q.ResetFailureStreak();l.Due=DateTime.MinValue;if(l.Track.LastFailure!=default)l.Track.RecoveredCount=0;}
  }
  void ControllerFault(){
   var now=Now;
   if(Closed||now<controllerRetry)return;
   controllerRetry=now.AddSeconds(5);
   ResetProbeEvidence(now);
   Log("内核控制器异常，暂缓线路判定");
  }
 int OrdinaryDelay(Line l)=>Math.Min(3600,Strategy.OrdinarySeconds*(1+Math.Min(3,l.Q.Failures)));
 internal void UpdateStrategy(Pref p){
  var old=Strategy;
  Pref=p;
  if(old==Strategy)return;
  strategyRevision++;
  CancelBenchmark();
   foreach(var r in Routes){r.Settings=Strategy;r.Policy.Selected(r.SelectedAt,Strategy.ProtectionMinutes);}
   foreach(var l in Lines)l.Track.Configure(Strategy);
  foreach(var l in Lines){
   if(old.TestUrl!=Strategy.TestUrl||old.AlternateUrl!=Strategy.AlternateUrl){
    l.Q=new();l.Bench.Clear();
    l.Due=DateTime.MinValue;
   }else if(l.Due!=DateTime.MinValue&&l.Q.LastAt!=default){
    l.Due=l.Q.LastAt.AddSeconds(OrdinaryDelay(l));
   }
  }
 }
  async Task<int> Measure(Line l,string url,int seconds,CancellationToken cancel=default)
   =>await MeasureDelay(l,url,seconds,cancel)??0;

  // Only the delay endpoint's documented test failures are evidence against a line.
  async Task<int?> MeasureDelay(Line l,string url,int seconds,CancellationToken cancel=default,bool verifyStatus=false){
  try{
   int limit=seconds*1000;
   using var time=CancellationTokenSource.CreateLinkedTokenSource(checkStop.Token,cancel);time.CancelAfter(limit+500);
   bool strict=HiProxCore;
   using var resp=await Api.GetAsync("proxies/"+l.Id+"/delay?timeout="+limit+(strict?"&strict=1":"")+"&expected=204&url="+Uri.EscapeDataString(url),time.Token);
    if(!resp.IsSuccessStatusCode&&resp.StatusCode is not (HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout))return null;
    var json=await resp.Content.ReadFromJsonAsync<JsonElement>(cancellationToken:time.Token);
    if(json.ValueKind!=JsonValueKind.Object)return null;
    if(resp.IsSuccessStatusCode){
     if(!json.TryGetProperty("delay",out var delay)||delay.ValueKind!=JsonValueKind.Number||!delay.TryGetInt32(out int ms)||ms<=0)return null;
     if(strict||!verifyStatus)return ms;
     // Mihomo records an unexpected HTTP code in extra[url].alive even when delay is positive.
     var proxy=await Api.GetFromJsonAsync<JsonElement>("proxies/"+l.Id,time.Token);
     if(proxy.ValueKind!=JsonValueKind.Object||!proxy.TryGetProperty("extra",out var extra)||extra.ValueKind!=JsonValueKind.Object||
        !extra.TryGetProperty(url,out var state)||state.ValueKind!=JsonValueKind.Object||!state.TryGetProperty("alive",out var alive))return null;
     return alive.ValueKind switch{JsonValueKind.True=>ms,JsonValueKind.False=>0,_=>null};
    }
    if(!json.TryGetProperty("message",out var message)||message.ValueKind!=JsonValueKind.String)return null;
    return (resp.StatusCode,message.GetString()) switch{
     (HttpStatusCode.ServiceUnavailable,"An error occurred in the delay test")=>0,
     (HttpStatusCode.GatewayTimeout,"Timeout")=>0,
     _=>null
    };
   }catch(Exception e) when(e is HttpRequestException or OperationCanceledException or JsonException or ObjectDisposedException or IOException){return null;}
  }
  public Task Probe(Line l,bool alternate=false)=>ProbeLine(l,alternate);
  async Task<int?> ProbeLine(Line l,bool alternate=false){
   if(l.Testing||Closed||Api==null||!CheckOnline()||Now<controllerRetry)return null;
   l.Testing=true;
   try{return await ProbeCore(l,alternate);}finally{l.Testing=false;}
  }
  async Task<int?> ProbeCore(Line l,bool alternate,bool verify=false){
   if(Closed||!CheckOnline()||Now<controllerRetry)return null;
   int epoch=networkEpoch,revision=strategyRevision;
   bool Current()=>!Closed&&CheckOnline()&&epoch==networkEpoch&&revision==strategyRevision;
   var strategy=Strategy;
   bool custom=strategy.TestUrl!="";
   bool primary=Routes.Any(r=>r.Active==l);
   string url=custom?strategy.TestUrl:alternate?Alternate:TestUrl;
   int? ms=await MeasureDelay(l,url,primary||alternate||verify?strategy.MainTimeoutSeconds:Math.Clamp(Pref.TimeoutSeconds,2,8),verifyStatus:verify||primary||custom||Routes.Any(r=>r.Active==null));
   var fallback=strategy.AlternateUrl!=""?strategy.AlternateUrl:custom?"":Alternate;
   bool confirmed=false;
   if(ms==0&&Current()&&!alternate
    &&(verify||primary||Routes.Any(r=>r.Active==null||r.PreferredBackup==l||r.Secondary==l)||l.Q.LastAt!=default)
    &&Uri.TryCreate(url,UriKind.Absolute,out var first)&&Uri.TryCreate(fallback,UriKind.Absolute,out var second)
    &&!string.Equals(first.IdnHost.TrimEnd('.'),second.IdnHost.TrimEnd('.'),StringComparison.OrdinalIgnoreCase)){
    ms=await MeasureDelay(l,fallback,strategy.MainTimeoutSeconds,verifyStatus:true);
    confirmed=ms==0;
   }
   if(!Current())return null;
   if(ms is not int sample){
    ControllerFault();
    return null;
   }
   var now=Now;
   Completed++;
   l.ProbeEpoch=epoch;
   l.Q.Add(sample,now,confirmed);
   l.Track.Sample(sample,now);
   if(l.Track.LastFailure!=default&&l.Track.Recovered(now))l.Track.Release();
   l.Due=now.AddSeconds(OrdinaryDelay(l));
   Sampled?.Invoke(l,sample);
   return sample;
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
    int? sample=await ProbeCore(l,false,true);
   if(Closed)throw new InvalidDataException("线路引擎已关闭");
   if(!CheckOnline())throw new InvalidDataException("本机网络不可用，线路探测已暂停");
    if(sample==null)throw new InvalidDataException("内核控制器未完成探测，请稍后重试");
    if(sample<=0||l.Excluded)throw new InvalidDataException("线路探测失败，无法手动选择");
   if(backup){
    if(second){r.Secondary=l;r.MissingSecond="";}
    else{r.PreferredBackup=l;r.MissingFirst="";}
    return;
   }

   bool changed=r.Active!=l||r.Paused||r.SelectorUncertain;
   if(changed)await Select(r,l,true);
   if(Closed)throw new InvalidDataException("线路引擎已关闭");
   if(!changed&&!resumeRequested)r.Pinned=l;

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
   try{
    using var resp=await Api.PutAsJsonAsync("proxies/"+r.Key,new{name=target});
    resp.EnsureSuccessStatusCode();
    var actual=await Api.GetFromJsonAsync<JsonElement>("proxies/"+r.Key);
    if(actual.ValueKind!=JsonValueKind.Object||!actual.TryGetProperty("now",out var selected)
     ||selected.ValueKind!=JsonValueKind.String||selected.GetString()!=target)throw new InvalidDataException("内核未确认线路选择");
    r.SelectorUncertain=false;
   }catch(Exception e) when(e is HttpRequestException or OperationCanceledException or JsonException or ObjectDisposedException or InvalidDataException){
    // The PUT may have succeeded even if the readback failed.
    r.SelectorUncertain=r.Active!=null;
    ControllerFault();
    throw;
   }
  }
  void CompleteSelection(Route r,Line line,bool manual){
   var previous=r.Active;
   var now=Now;
   bool failed=previous!=null&&previous!=line&&previous.Q.Failed(now,Strategy.FailoverFailures);
   string reason=manual?"手动选择":failed?$"连续 {previous.Q.ConfirmedFailures} 轮多目标探测失败，已切换":"选定线路";
   if(!manual&&failed)previous.Track.Quarantine(now,Strategy);
   if(manual||line.Track.Recovered(now))line.Track.Release();
   Revision++;r.Active=line;r.SelectedAt=now;r.Policy.Selected(now,Strategy.ProtectionMinutes);
   if(manual)r.Pinned=resumeRequested?null:line;
   else if(r.Pinned!=null&&r.Pinned!=line)r.Pinned=null;
  if(r.PreferredBackup?.Signature==line.Signature)r.PreferredBackup=!manual&&previous!=line?previous:null;
  if(r.Secondary?.Signature==line.Signature)r.Secondary=!manual&&previous!=line?previous:null;
  SelectionChanged?.Invoke();
  Log((r.Key=="MAIN"?"主线路":r.Key)+"  "+reason+" → "+line.Name+"  ·  "+line.Q.LastMs+" ms");
 }
  public async Task Warm(){
   var main=Routes[0];
   var saved=new Dictionary<Route,Line>();
   foreach(var r in Routes){
    bool pinned=r==main&&!string.IsNullOrEmpty(Pref.ManualPrimary);
    string sig=pinned?Pref.ManualPrimary:Pref.Selections.GetValueOrDefault(r.Key,r==main?Pref.Last:"");
    if(string.IsNullOrEmpty(sig))continue;
    var line=r.Pool.Where(x=>!x.Excluded&&x.Signature==sig).OrderBy(x=>x.IsNotice).FirstOrDefault();
    if(line!=null)saved.Add(r,line);
    else if(pinned||r.Fixed||Strategy.SameRegion||Strategy.StopOnExhaustion)
     throw new InvalidDataException("已固定线路缺失或被过滤，请先手动更换线路或放宽限制");
   }
   // Restore the persisted selector before probing, including when its line is down.
   if(saved.Count>0)graceUntil=Now.AddSeconds(RecoveryGraceSeconds);
   foreach(var pair in saved){
    if(pair.Key==main&&pair.Value.Signature==Pref.ManualPrimary)main.Pinned=pair.Value;
    await Select(pair.Key,pair.Value);
   }
   main.PreferredBackup=main.Pool.FirstOrDefault(x=>x.Signature==Pref.Backup);
   main.Secondary=main.Pool.FirstOrDefault(x=>x.Signature==Pref.Backup2&&x.Signature!=Pref.Backup);
   if(main.PreferredBackup==null)main.MissingFirst=Pref.Backup;
   if(main.Secondary==null)main.MissingSecond=Pref.Backup2;
   var candidates=Routes.Where(r=>r.Active==null).SelectMany(r=>r.Pool.Where(x=>!x.Excluded)
    .OrderByDescending(l=>l.Region==r.Region).ThenBy(l=>l.IsNotice).DistinctBy(x=>x.Signature).Take(3));
   if(saved.Count==0)
    candidates=new[]{main.PreferredBackup,main.Secondary}.Where(l=>l!=null&&!l.Excluded).Concat(candidates)
     .Concat(Lines.Where(l=>!l.Excluded&&!l.IsNotice).DistinctBy(x=>x.Region))
     .Concat(Lines.Where(l=>!l.Excluded).OrderBy(l=>l.IsNotice));
   var restored=saved.Values.Distinct().ToArray();
   var initial=restored.Concat(candidates).Distinct().Take(36).ToList();
   int parallel=saved.Count>0?2:ParallelLimit;
  var watch=Stopwatch.StartNew();
  var running=new List<Task>();
  int pos=0;
  while(!Closed){
    while(pos<initial.Count&&running.Count<parallel&&Now>=controllerRetry)running.Add(Probe(initial[pos++]));
   Peak=Math.Max(Peak,running.Count);
   if(running.Count==0)break;
   await Task.WhenAny(running);
   foreach(var t in running.Where(t=>t.IsCompleted).ToArray()){await t;running.Remove(t);}
    if(restored.Any(x=>x.Testing)||pos<restored.Length)continue;
    if(Routes.All(r=>r.Active!=null||r.Pool.Any(x=>!x.Excluded&&x.Q.Ready(Now)&&(x.Region==r.Region||r.Region=="")))){
    if(watch.ElapsedMilliseconds<1000&&running.Count>0&&Completed<4)continue;
    break;
   }
   if(watch.Elapsed.TotalSeconds>=9)break;
  }
  if(Closed)throw new OperationCanceledException();
   foreach(var r in Routes.Where(r=>r.Active==null))await Decide(r);
  // Warm probes already in flight keep their slots. Tick fills freed slots.
 }
  public async Task Decide(Route r){
   if(r.Changing||Closed||!CheckOnline()||Now<r.Retry||Now<controllerRetry)return;
   r.Changing=true;
   try{
     var a=r.Active;
     var now=Now;
     if(a==null){
      var pick=r.Eligible(now).Where(l=>l.ProbeEpoch==networkEpoch&&l.Available(now))
       .OrderBy(l=>l.IsNotice).ThenByDescending(l=>l.Merit).ThenBy(l=>l.Id,StringComparer.Ordinal).FirstOrDefault();
      if(pick!=null)await Select(r,pick);
      return;
     }
     if(r.SelectorUncertain){
      await SwitchGroup(r,r.Paused?"REJECT":a.Id);
      return;
     }
     if(a.ProbeEpoch!=networkEpoch||a.Testing||now<graceUntil)return;
     if(r.Paused&&a.Q.Ready(now)&&a.Q.ConsecutiveSuccesses>=Strategy.RecoverySuccesses){
      await Select(r,a);Log("原线路复核通过，已恢复该组流量");return;
     }
     if(r.Fixed)return;
     int needed=Strategy.FailoverFailures;
     int revision=strategyRevision,epoch=networkEpoch;
     // A line may also be probed by another route while a standby is being verified.
     bool Failed()=>!Closed&&CheckOnline()&&epoch==networkEpoch&&revision==strategyRevision
      &&r.Active==a&&!r.Fixed&&!a.Testing&&a.Q.Failed(Now,needed);
     if(Strategy.Mode=="performance"&&!r.Paused&&a.Q.Failures==0){
      var candidate=r.Eligible(now).Where(x=>x.ProbeEpoch==epoch&&x.Available(now)&&!x.IsNotice&&x.Merit>a.Merit)
       .OrderByDescending(x=>x.Merit).FirstOrDefault();
      if(!r.Policy.Improved(a.Q,candidate?.Q,now)||candidate.Testing||pending>=TotalLimit)return;
      r.Policy.ResetImprovement();
      if(await VerifyBackup(r,candidate)&&!Closed&&CheckOnline()&&epoch==networkEpoch&&revision==strategyRevision
       &&r.Active==a&&!r.Fixed&&candidate.Merit>a.Merit&&Policy.Faster(a.Q,candidate.Q,Now))await Select(r,candidate);
      return;
     }
     r.Policy.ResetImprovement();
     if(!Failed())return;
     var tried=new HashSet<string>();
     while(tried.Count<2&&Failed()&&pending<TotalLimit){
      var at=Now;
      var eligible=r.Eligible(at);
      var pick=new[]{r.PreferredBackup,r.Secondary}.Where(x=>x!=null&&x.Track.Recovered(at)
       &&(x.Testing||x.Q.LastMs>0||at>=x.Q.LastAt.AddSeconds(x==r.PreferredBackup?Strategy.Backup1Seconds:Strategy.Backup2Seconds)))
       .Concat(r.ReadyOrder(at)).FirstOrDefault(x=>!tried.Contains(x.Signature)&&eligible.Contains(x)
        &&(!r.Paused||x.Q.ConsecutiveSuccesses>=Strategy.RecoverySuccesses));
      if(pick==null)break;
      if(pick.Testing)return;
      tried.Add(pick.Signature);
      if(await VerifyBackup(r,pick)&&Failed()){await Select(r,pick);return;}
     }
     if(!r.Paused&&Strategy.StopOnExhaustion&&Failed()&&pending<TotalLimit&&!r.ReadyOrder(Now).Any())
      await PauseGroup(r,a);
   }finally{r.Changing=false;}
 }
 async Task PauseGroup(Route r,Line a){
  await SwitchGroup(r,"REJECT");
  if(Closed)return;
   r.Active=a;r.Paused=true;Revision++;
  Log(r.Key+" 备用耗尽，已暂停该组新连接，后台继续复测");
 }
  async Task<bool> VerifyBackup(Route r,Line pick){
  if(pick.Testing||pending>=TotalLimit)return false;
  pick.Testing=true;
  try{
    return (await ProbeCore(pick,false,true)).GetValueOrDefault()>0&&pick.Available(Now)&&r.Eligible(Now).Contains(pick);
  }finally{pick.Testing=false;}
 }
  int pending=>Lines.Count(x=>x.Testing);
  readonly ProbeBudget batch=new(1);
  public int Rescan(HashSet<string> ids=null){
  if(Closed||Dead||rescan)throw new InvalidDataException("内核不可用或正在检测");
  var targets=Lines.Where(l=>!l.Excluded&&(ids==null||ids.Contains(l.Id))).ToArray();
  if(targets.Length==0)throw new InvalidDataException("没有符合条件的可测线路");
  if(ids==null)BeginChecks();
   batch.Reset(ParallelLimit);
   rescan=true;
   foreach(var l in targets)if(!l.Testing)queue.Enqueue(l);
   Pump();
  return targets.Length;
 }
 public void Tick(){
   if(Closed||Api==null||Core?.HasExited==true||!CheckOnline()||Now<controllerRetry)return;
   var now=Now;
   foreach(var r in Routes)Consider(r);
   foreach(var r in Routes){
    var a=r.Active;
    if(r.Changing||a==null||a.Testing||pending>=TotalLimit)continue;
    int seconds=r.Paused?5:!r.Fixed&&a.Q.ConfirmedFailures>0?Math.Min(15,a.Q.ConfirmedFailures+2):Math.Max(1,Pref.Interval);
     if(a.ProbeEpoch!=networkEpoch||a.Q.LastAt==default||now>=graceUntil&&now>=a.Q.LastAt.AddSeconds(seconds))Run(a);
   }
   if(rescan){Pump();return;}
   if(now<graceUntil||Now<controllerRetry)return;
   var primary=Routes.Select(r=>r.Active).Where(l=>l!=null).ToHashSet();
   var slots=Routes.SelectMany(r=>r.BackupSlots(now)).ToHashSet();
   var searching=Routes.Where(r=>r.Active==null||!r.Fixed&&r.Active.Q.ConfirmedFailures>0&&!r.ReadyOrder(now).Any()).ToArray();
   if(ReduceProbes&&searching.Length==0&&Routes.All(r=>r.Active?.Q.Failures==0))return;
   bool NeedsCheck(Line l)=>now>=l.Q.LastAt.AddSeconds(Strategy.Backup1Seconds)
    &&(l.Track.LastFailure!=default||searching.Any(r=>r.Allowed(l)&&r.Pool.Contains(l)));
   var due=Routes.SelectMany(r=>r.DueBackups(now,Strategy)).Concat(Lines.Where(l=>!slots.Contains(l)&&(l.Due<=now||NeedsCheck(l)))
    .OrderBy(l=>l.Due)).Distinct().Where(l=>!primary.Contains(l)&&!l.Excluded&&!l.Testing);
   int limit=searching.Length>0||Routes.Any(r=>r.Active?.Q.Failures>0)?1:background.Limit(BackgroundLimit);
   foreach(var l in due.Take(Math.Max(0,limit-pending)).ToArray()){
    if(Now<controllerRetry)break;
    Run(l,background);
   }
  }
  int BackgroundLimit=>Math.Min(ParallelLimit,Strategy.BackgroundParallel);
  internal sealed class ProbeBudget(int limit){
   int size=limit,samples,failures;
   public int Limit(int max)=>Math.Min(size,max);
   public void Reset(int value){size=value;samples=failures=0;}
   public void Observe(bool success,int max){
    if(!success)failures++;
    if(++samples<Math.Max(4,Limit(max)))return;
    if(failures*3>=samples)size=Math.Max(1,Limit(max)/2);
    else if(failures==0)size=Math.Min(max,Limit(max)+1);
    samples=failures=0;
   }
  }
 bool pumping;
 void Pump(){
   if(Closed||pumping||queue.Count==0||!CheckOnline()||Now<controllerRetry){
   if(Remaining==0)rescan=false;
   return;
  }
  pumping=true;
  try{
    while(queue.Count>0&&pending<batch.Limit(ParallelLimit)&&Now>=controllerRetry){
     var l=queue.Dequeue();
     if(l.Excluded||l.Testing||Routes.Any(r=>r.Changing&&r.Active==l))continue;
     Run(l,batch);
   }
  }finally{pumping=false;if(Remaining==0)rescan=false;}
 }
  async void Run(Line l,ProbeBudget budget=null){
   try{
    var t=ProbeLine(l);Peak=Math.Max(Peak,pending);
    if(await t is int sample)budget?.Observe(sample>0,budget==batch?ParallelLimit:BackgroundLimit);
   }
  catch(Exception e){if(!Closed)Log("检测异常 "+Shell.ErrorHint(e));}
   finally{if(rescan)Pump();}
 }
 async void Consider(Route r){
   try{await Decide(r);}catch(Exception e){if(!Closed){r.Retry=Now.AddSeconds(5);Log("切换失败 "+Shell.ErrorHint(e));}}
 }
 public async Task<JsonElement> Traffic(bool details=true){
  using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(4));
  bool summary=HiProxCore&&!details;
  var root=await Api.GetFromJsonAsync<JsonElement>(summary?"connections?summary=1":"connections",stop.Token);
  if(summary)Count=root.GetProperty("count").GetInt32();
  else{
   var connections=root.GetProperty("connections");
   Count=connections.ValueKind==JsonValueKind.Array?connections.GetArrayLength():0;
  }
  Up=root.GetProperty("uploadTotal").GetInt64();Down=root.GetProperty("downloadTotal").GetInt64();
  return root;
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
