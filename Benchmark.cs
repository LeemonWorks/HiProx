using System.Net.Http.Json;
using System.Net.Sockets;

sealed class BenchReading {
 internal const int MinimumSampleBytes=1024*1024;
 internal static readonly TimeSpan DelayFreshness=TimeSpan.FromMinutes(10),SpeedFreshness=TimeSpan.FromHours(6);
 internal int TcpValue,FirstValue;
 internal int Tcp=>Fresh(DateTime.UtcNow,TcpAt,DelayFreshness)?TcpValue:0;
 internal int First=>Fresh(DateTime.UtcNow,FirstAt,DelayFreshness)?FirstValue:0;
 internal int Attempts,Passed,Epoch;
 internal double? Median,LastSpeed;
 internal DateTime StandardAt;
 internal int DownloadFirst,FirstBytes,BodyMs,Bytes,LongestGap;
 internal bool LowConfidence,DownloadFailed,Tun;
 internal string DownloadOutcome="";
 internal double? Speed=>CurrentSpeed(DateTime.UtcNow);
 internal string DownloadState=>DownloadOutcome!=""?DownloadOutcome:
  LowConfidence&&Speed is double speed?$"低置信 · {speed:F2} MB/s":"";
 internal double? CurrentSpeed(DateTime now)=>
  Running!="download"&&!DownloadFailed&&Fresh(now,SpeedAt,SpeedFreshness)?LastSpeed:null;
 internal void StartDownload(int limit){
  DownloadFirst=FirstBytes=BodyMs=Bytes=LongestGap=0;
  DownloadFailed=false;LowConfidence=limit<MinimumSampleBytes;DownloadOutcome="";
 }
 internal DateTime TcpAt,FirstAt,SpeedAt;
 internal string Running="",Error="";
 internal static int Age(DateTime now,DateTime at)=>at==default?-1:(int)Math.Clamp((now-at).TotalSeconds,0,int.MaxValue);
 internal static bool Fresh(DateTime now,DateTime at,TimeSpan lifetime)=>at!=default&&now>=at&&now-at<=lifetime;
 internal static double? SampleMedian(List<int> samples){
  if(samples.Count==0)return null;
  samples.Sort();
  return (samples[(samples.Count-1)/2]+(double)samples[samples.Count/2])/2;
 }
 internal static bool SupportsTcp(Line line)=>line.Type is "ss" or "ssr" or "vmess" or "vless" or "trojan" or "http" or "socks5" or "snell" or "anytls";
 internal void Clear(){
  StartDownload(MinimumSampleBytes);
  TcpValue=FirstValue=Attempts=Passed=0;Median=LastSpeed=null;
  TcpAt=FirstAt=StandardAt=SpeedAt=default;Error="";
 }
}

partial class Engine {
 int benchPort;
 internal int NetworkEpochForSpeed=>networkEpoch;
 CancellationTokenSource benchStop;
 bool measuringDownload;
 DateTime quietUntil;
 internal void ObserveTraffic(double rate){
  if(rate>=512*1024)quietUntil=Now.AddSeconds(8);
 }
 internal bool ReduceProbes=>measuringDownload||Now<quietUntil;
  public bool SpeedBusy=>benchStop!=null||queueStop!=null;
  internal const int SpeedBytes=SpeedBudget.DefaultMiB*SpeedBudget.MiB;
   internal int SpeedBudgetMiB {get;set;}=SpeedBudget.DefaultMiB;
   internal string SpeedUrl;
    internal double? FreshSpeed(Line line){
     var r=line.Bench;
     if(line.Excluded||r.Epoch!=networkEpoch||r.Tun!=TunOn||r.LowConfidence)return null;
     return r.CurrentSpeed(Now) is double speed&&speed>0&&double.IsFinite(speed)&&!Dead?speed:null;
   }
   internal object BenchState(Line line){
    var r=line.Bench;
    var now=Now;
     bool current=r.Epoch==networkEpoch&&r.Tun==TunOn;
    return new{
     attempts=current?r.Attempts:0,passed=current?r.Passed:0,
     median=current&&BenchReading.Fresh(now,r.StandardAt,BenchReading.DelayFreshness)?r.Median:null,
     age=current?BenchReading.Age(now,r.StandardAt):-1,
      lowConfidence=current&&r.LowConfidence,lastSpeed=current?r.LastSpeed:null,
      lastAge=current?BenchReading.Age(now,r.SpeedAt):-1,failed=current&&r.DownloadFailed,
     history=ShowBenchHistory(line)?SpeedHistory.Recent(line.Signature,now):Array.Empty<SpeedHistory.Row>()
    };
   }
  public void CancelBenchmark(){
   CancelSpeedQueue();
   benchStop?.Cancel();
  }

  internal static bool SampleReady(int bytes,int ms,int limit=SpeedBytes)=>bytes>=limit||
  ms>=6000&&bytes>=32768||ms>=12000&&bytes>=8192;
  internal static async Task<double> ReadDownload(Stream stream,CancellationToken ct,BenchReading reading=null,Stopwatch request=null,int limit=SpeedBytes){
  reading??=new();
   var buf=new byte[Math.Min(65536,limit)];
   using var idle=CancellationTokenSource.CreateLinkedTokenSource(ct);
   var clock=new Stopwatch();
    var bodyStart=Stopwatch.StartNew();
  while(true){
   idle.CancelAfter(reading.Bytes==0?12000:5000);
   int n;
    try{n=await stream.ReadAsync(buf.AsMemory(0,Math.Min(buf.Length,limit-reading.Bytes)),idle.Token);}
   catch(OperationCanceledException)when(!ct.IsCancellationRequested&&idle.IsCancellationRequested){
    throw new InvalidDataException(reading.Bytes==0?"等待首个数据块超时":"正文传输停顿超过 5 秒");
   }
    if(n==0){
     ct.ThrowIfCancellationRequested();
     throw new InvalidDataException("下载提前结束，未更新速度");
    }
     if(reading.Bytes==0){
      reading.DownloadFirst=(int)(request??bodyStart).ElapsedMilliseconds;
      reading.FirstBytes=n;
      clock.Start();
   }
    var elapsed=clock.Elapsed;
    int ms=(int)elapsed.TotalMilliseconds;
   reading.LongestGap=Math.Max(reading.LongestGap,ms-reading.BodyMs);
    reading.BodyMs=ms;
    reading.Bytes+=n;
     ct.ThrowIfCancellationRequested();
     if(SampleReady(reading.Bytes,ms,limit)){
      int timedBytes=reading.Bytes-reading.FirstBytes;
      reading.LowConfidence=limit<BenchReading.MinimumSampleBytes||timedBytes<16*1024||ms<20;
      // Exclude the first block and request latency when the body timing is usable.
       return timedBytes>0&&ms>0?timedBytes/1_000_000d/elapsed.TotalSeconds:
       reading.Bytes/1_000_000d/Math.Max(.001,(request??bodyStart).Elapsed.TotalSeconds);
    }
  }
 }
  internal static async Task<double> Download(HttpClient client,string url,CancellationToken ct,BenchReading reading,int limit=SpeedBytes){
  using var request=new HttpRequestMessage(HttpMethod.Get,url);
  request.Headers.CacheControl=new(){NoCache=true,NoStore=true};
  request.Headers.AcceptEncoding.ParseAdd("identity");
  var elapsed=Stopwatch.StartNew();
  using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
   if(response.StatusCode!=HttpStatusCode.OK||string.Equals(response.Content.Headers.ContentType?.MediaType,"text/html",StringComparison.OrdinalIgnoreCase)||
      response.Content.Headers.ContentEncoding.Any(x=>!x.Equals("identity",StringComparison.OrdinalIgnoreCase))||
      response.Content.Headers.ContentLength is long size&&size!=limit)
   throw new InvalidDataException("测速文件响应异常，未更新速度");
  using var stream=await response.Content.ReadAsStreamAsync(ct);
   return await ReadDownload(stream,ct,reading,elapsed,limit);
 }
 async Task BindBenchmark(string id,CancellationToken ct){
  using var response=await Api.PutAsJsonAsync("proxies/BENCH",new{name=id},ct);
  response.EnsureSuccessStatusCode();
 }
  internal Task Benchmark(Line line,string mode)=>Benchmark(line,mode,SpeedBudget.Bytes(SpeedBudgetMiB),null);
  internal Task<(int Bytes,bool Cancelled)> BenchmarkAutomatic(Line line,int bytes,CancellationToken stop)=>
   Benchmark(line,"download",bytes,null,stop);
  async Task<(int Bytes,bool Cancelled)> Benchmark(Line line,string mode,int bytes,CancellationTokenSource queueOwner,CancellationToken stop=default){
   var r=line.Bench;
   if(mode=="cancel"){
    if(r.Running!="")CancelBenchmark();
    return default;
   }
   if(benchStop!=null||queueStop!=queueOwner||line.Excluded||!Lines.Contains(line)||Dead||!CheckOnline())
    throw new InvalidDataException("测速通道正忙或节点不可用");
   if(mode is not ("tcp" or "standard" or "first" or "download"))throw new InvalidDataException("未知测速类型");
   using var cancel=CancellationTokenSource.CreateLinkedTokenSource(checkStop.Token,queueOwner?.Token??stop);
   if(cancel.IsCancellationRequested)return (0,true);
   benchStop=cancel;
   using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
   timeout.CancelAfter(mode=="download"?30000:mode=="standard"?27000:10000);
   var ct=timeout.Token;
   int epoch=networkEpoch;
   var settings=Strategy;
   var defaultUrl=TestUrl;
   bool tun=TunOn;
   bool routed=mode is "first" or "download";
   if(r.Epoch!=epoch||r.Tun!=tun)r.Clear();
   r.Epoch=epoch;r.Tun=tun;
   r.Running=mode;r.Error="";
   measuringDownload=mode=="download";
   if(measuringDownload)r.StartDownload(bytes);
   if(mode=="tcp")r.TcpAt=default;
   if(mode=="first")r.FirstAt=default;
   if(mode=="standard"){
    r.Attempts=r.Passed=0;r.Median=null;r.StandardAt=default;
   }
   double? downloaded=null;
   DateTime downloadedAt=default;
   int transferred=0;
   bool valid=false;
  try{
   if(mode=="tcp"){
    if(!BenchReading.SupportsTcp(line))throw new InvalidDataException("该协议不适用 TCP 入口检测");
    if(TunOn)throw new InvalidDataException("TUN 可能改变入口路径，已跳过 TCP 直测");
    var host=line.Def["server"].ToString();
    int port=Convert.ToInt32(line.Def["port"]);
    var addresses=await Dns.GetHostAddressesAsync(host,ct);
    using var tcp=new TcpClient();
    var clock=Stopwatch.StartNew();
    await tcp.ConnectAsync(addresses,port,ct);
    ct.ThrowIfCancellationRequested();
     r.TcpValue=Math.Max(1,(int)clock.ElapsedMilliseconds);r.TcpAt=Now;
     return default;
   }
    var url=settings.TestUrl==""?defaultUrl:settings.TestUrl;
    if(mode=="standard"){
     var samples=new List<int>(3);
     for(int i=0;i<3;i++){
      int ms=await MeasureDelay(line,url,settings.MainTimeoutSeconds,ct,verifyStatus:true)??0;
      ct.ThrowIfCancellationRequested();
      r.Attempts++;
      if(ms>0)samples.Add(ms);
      r.Passed=samples.Count;
     }
     r.Median=BenchReading.SampleMedian(samples);r.StandardAt=Now;
     if(r.Passed!=3)r.Error=$"统一延迟仅成功 {r.Passed}/3 次";
     return default;
   }
   await BindBenchmark(line.Id,ct);
    using var client=new HttpClient(new SocketsHttpHandler{
     Proxy=new WebProxy("http://127.0.0.1:"+benchPort),UseProxy=true,UseCookies=false,AllowAutoRedirect=false,MaxResponseDrainSize=0
   }){Timeout=Timeout.InfiniteTimeSpan};
   if(mode=="first"){
    using var req=new HttpRequestMessage(HttpMethod.Head,url);
    var watch=Stopwatch.StartNew();
    using var response=await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct);
    if(response.StatusCode!=HttpStatusCode.NoContent)throw new InvalidDataException("首次请求未返回 204");
    ct.ThrowIfCancellationRequested();
     r.FirstValue=Math.Max(1,(int)watch.ElapsedMilliseconds);r.FirstAt=Now;
   }else{
     var downloadUrl=SpeedUrl??FormattableString.Invariant($"https://speed.cloudflare.com/__down?bytes={bytes}");
     var value=await Download(client,downloadUrl,ct,r,bytes);
     ct.ThrowIfCancellationRequested();
     downloaded=value;
     downloadedAt=Now;
   }
  }catch(OperationCanceledException){r.Error=cancel.IsCancellationRequested?"已取消测速":"测速超时";}
  catch(InvalidDataException e){r.Error=e.Message;}
  catch(Exception e)when(e is HttpRequestException or IOException or SocketException or ArgumentException or ObjectDisposedException or FormatException or OverflowException or KeyNotFoundException){
   r.Error="测速失败 · "+Shell.ErrorHint(e);
   }finally{
    string resetError=null;
    if(routed&&!Closed){
     try{using var reset=new CancellationTokenSource(2000);await BindBenchmark("REJECT",reset.Token);}
     catch(Exception e)when(e is HttpRequestException or OperationCanceledException or InvalidOperationException or IOException){
      resetError="未能复位独立测速通道 · "+Shell.ErrorHint(e);
     }
    }
    if(measuringDownload)transferred=r.Bytes;
    if(queueOwner!=null)queueBytes+=transferred;
    valid=!Closed&&epoch==networkEpoch&&tun==TunOn&&settings.TestUrl==Strategy.TestUrl&&
     settings.AlternateUrl==Strategy.AlternateUrl&&defaultUrl==TestUrl;
    if(!valid){
     r.Clear();
     r.Error="检测环境已变化，请重新测速";
    }else if(measuringDownload){
     r.DownloadFailed=downloaded==null;
     if(downloaded!=null){r.LastSpeed=downloaded;r.SpeedAt=downloadedAt;}
     else r.DownloadOutcome=cancel.IsCancellationRequested?"已取消":r.Bytes>0?"中断":"失败";
    }
    measuringDownload=false;
    r.Running="";benchStop=null;
    if(valid&&mode=="standard"&&r.StandardAt!=default)
     RecordSpeedHistory(line,r.StandardAt,r.Attempts,r.Passed,r.Median,null);
    if(valid&&mode=="download"&&(downloaded!=null||!cancel.IsCancellationRequested))
     RecordSpeedHistory(line,downloaded!=null?downloadedAt:Now,1,downloaded!=null?1:0,null,r.LowConfidence?null:downloaded);
    if(resetError!=null&&!Closed)Log(resetError);
   }
   return (transferred,!valid||cancel.IsCancellationRequested);
 }
}

partial class Shell {
 DateTime nextDownload;
 DateTime autoBudgetNoticeDay;
 bool autoBudgetError;
 int scheduledMinutes;
 Line scheduledLine;
 Engine scheduledEngine;
 CancellationTokenSource scheduledStop;
 async void StartBenchmark(Engine engine,Line line,string mode){
  try{
   var task=engine.Benchmark(line,mode);
    try{Render();}
    finally{await task;}
    if(mode=="download"&&engine==live&&line==engine.Routes[0].Active&&scheduledMinutes>0)
    nextDownload=DateTime.UtcNow.AddMinutes(scheduledMinutes);
  }catch(Exception e){if(!quitting)Log(Explain(e));}
  finally{if(!quitting&&engine==live)Render();}
 }
 bool CanAutoDownload(Engine engine,Line main,int minutes){
  var route=engine.Routes[0];
  return engine==live&&!engine.Dead&&minutes>0&&engine.Strategy.DownloadMinutes==minutes&&
   connectedNow&&Scene=="standard"&&!route.Paused&&!route.Changing&&main!=null&&
   route.Active==main&&!main.Excluded&&main.Q.Ready(DateTime.UtcNow);
 }
 void BenchmarkTick(Engine engine){
  if(smoke)return;
  var minutes=engine.Strategy.DownloadMinutes;
  var now=DateTime.UtcNow;
  if(scheduledMinutes!=minutes){
   scheduledMinutes=minutes;
   nextDownload=now.AddMinutes(minutes);
   scheduledStop?.Cancel();
  }
  if(scheduledStop!=null){
   if(scheduledEngine!=engine||!CanAutoDownload(engine,scheduledLine,minutes))scheduledStop.Cancel();
   return;
  }
  var main=engine.Routes[0].Active;
  if(!CanAutoDownload(engine,main,minutes)||busy||engine.ReduceProbes||engine.SpeedBusy||engine.Scanning||now<nextDownload)return;
  nextDownload=now.AddMinutes(minutes);
  RunAutomaticDownloads(engine,main,minutes);
 }
 async void RunAutomaticDownloads(Engine engine,Line main,int minutes){
  using var stop=new CancellationTokenSource();
  scheduledStop=stop;scheduledEngine=engine;scheduledLine=main;
  try{
   var candidates=pref.AutoCandidates?engine.SpeedCandidates(engine.Lines,main):Array.Empty<Line>();
   foreach(var line in candidates.Prepend(main)){
    if(quitting||stop.IsCancellationRequested||!CanAutoDownload(engine,main,minutes)||
       busy||engine.SpeedBusy||engine.Scanning||!engine.StrategyOnline)break;
    if(line!=main&&(!pref.AutoCandidates||!engine.HealthySpeedCandidate(line)))continue;
    var day=DateTime.UtcNow.Date;
    int limit=SpeedHistory.Reserve(day,pref.AutoBudgetMiB);
    autoBudgetError=false;
    if(limit==0){NotifyAutoBudget(day);break;}
    using var dailyStop=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
    var untilMidnight=day.AddDays(1)-DateTime.UtcNow;
    if(untilMidnight<=TimeSpan.Zero){SpeedHistory.Settle(day,limit,0);break;}
    dailyStop.CancelAfter(untilMidnight);
    var task=engine.BenchmarkAutomatic(line,limit,dailyStop.Token);
    (int Bytes,bool Cancelled) result=default;
    try{Render();}
    finally{
     result=await task;
     SpeedHistory.Settle(day,limit,result.Bytes);
    }
    if(SpeedHistory.Used(day)>=SpeedBudget.AutoBytes(pref.AutoBudgetMiB))NotifyAutoBudget(day);
    if(result.Cancelled)break;
   }
  }catch(Exception error)when(SpeedHistory.StorageError(error)){
   if(!quitting&&!autoBudgetError)Log("自动下载测速已停止 · 每日预算存取失败 · "+Explain(error));
   autoBudgetError=true;
  }catch(Exception error){
   if(!quitting)Log(Explain(error));
  }finally{
   scheduledStop=null;scheduledEngine=null;scheduledLine=null;
   if(!quitting&&engine==live)Render();
  }
 }
 void NotifyAutoBudget(DateTime day){
  if(quitting||autoBudgetNoticeDay==day)return;
  autoBudgetNoticeDay=day;
  Log("今日自动下载测速字节预算已用尽 · 手动测速仍可使用");
 }
}
