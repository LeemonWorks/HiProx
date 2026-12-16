using System.Net.Http.Json;
using System.Net.Sockets;

sealed class BenchReading {
 internal int Tcp,First;
 internal double? Speed;
 internal DateTime TcpAt,FirstAt,SpeedAt;
 internal string Running="",Error="";
 internal static int Age(DateTime now,DateTime at)=>at==default?-1:(int)Math.Max(0,(now-at).TotalSeconds);
 internal static bool SupportsTcp(Line line)=>line.Type is "ss" or "ssr" or "vmess" or "vless" or "trojan" or "http" or "socks5" or "snell" or "anytls";
 internal void Clear(){Tcp=First=0;Speed=null;TcpAt=FirstAt=SpeedAt=default;Error="";}
}

partial class Engine {
 int benchPort;
 CancellationTokenSource benchStop;
 public bool SpeedBusy=>benchStop!=null;
 internal const int SpeedBytes=8*1024*1024;
 internal string SpeedUrl="https://speed.cloudflare.com/__down?bytes=8388608";
 public void CancelBenchmark()=>benchStop?.Cancel();

 internal static async Task<double> ReadDownload(Stream stream,CancellationToken ct){
  var buf=new byte[65536];
  int total=0;
  var clock=Stopwatch.StartNew();
  while(total<SpeedBytes){
   int n=await stream.ReadAsync(buf.AsMemory(0,Math.Min(buf.Length,SpeedBytes-total)),ct).ConfigureAwait(false);
   if(n==0)throw new InvalidDataException("下载提前结束，未更新速度");
   total+=n;
  }
  return Math.Round(total/1_000_000d/Math.Max(0.001,clock.Elapsed.TotalSeconds),2);
 }
 internal static async Task<double> Download(HttpClient client,string url,CancellationToken ct){
  using var request=new HttpRequestMessage(HttpMethod.Get,url);
  request.Headers.CacheControl=new(){NoCache=true,NoStore=true};
  request.Headers.AcceptEncoding.ParseAdd("identity");
  using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
  if(response.StatusCode!=HttpStatusCode.OK||response.Content.Headers.ContentType?.MediaType=="text/html"||
     response.Content.Headers.ContentLength is long size&&size!=SpeedBytes)
   throw new InvalidDataException("测速文件响应异常，未更新速度");
  using var stream=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
  return await ReadDownload(stream,ct).ConfigureAwait(false);
 }
 async Task BindBenchmark(string id,CancellationToken ct){
  using var response=await Api.PutAsJsonAsync("proxies/BENCH",new{name=id},ct);
  response.EnsureSuccessStatusCode();
 }
 internal async Task Benchmark(Line line,string mode){
  var r=line.Bench;
  if(mode=="cancel"){
   if(r.Running!="")CancelBenchmark();
   return;
  }
  if(SpeedBusy||line.Excluded||!Lines.Contains(line)||Dead||!CheckOnline())
   throw new InvalidDataException("测速通道正忙或节点不可用");
  if(mode is not ("tcp" or "standard" or "first" or "download"))throw new InvalidDataException("未知测速类型");
  using var cancel=CancellationTokenSource.CreateLinkedTokenSource(checkStop.Token);
  benchStop=cancel;
  using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
  timeout.CancelAfter(mode=="download"?30000:mode=="standard"?27000:10000);
  var ct=timeout.Token;
  int epoch=networkEpoch;
  bool routed=mode is "first" or "download";
  r.Running=mode;r.Error="";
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
    r.Tcp=Math.Max(1,(int)clock.ElapsedMilliseconds);r.TcpAt=DateTime.UtcNow;
    return;
   }
   var url=Strategy.TestUrl==""?TestUrl:Strategy.TestUrl;
   if(mode=="standard"){
    // Manual diagnostics must not contribute failures or artificial recovery votes.
    var before=line.Q;
    var samples=new List<int>(3);
    for(int i=0;i<3;i++){
     int ms=await Measure(line,url,Strategy.MainTimeoutSeconds,ct);
     ct.ThrowIfCancellationRequested();
     if(ms>0)samples.Add(ms);
    }
    if(samples.Count!=3)throw new InvalidDataException($"统一延迟仅成功 {samples.Count}/3 次，保留原检测值");
    samples.Sort();
    if(line.Q==before)before.SetManualMedian(samples[1],DateTime.UtcNow);
    return;
   }
   await BindBenchmark(line.Id,ct);
   using var client=new HttpClient(new HttpClientHandler{
    Proxy=new WebProxy("http://127.0.0.1:"+benchPort),UseProxy=true,UseCookies=false,AllowAutoRedirect=false
   }){Timeout=Timeout.InfiniteTimeSpan};
   if(mode=="first"){
    using var req=new HttpRequestMessage(HttpMethod.Head,url);
    var watch=Stopwatch.StartNew();
    using var response=await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct);
    if(response.StatusCode!=HttpStatusCode.NoContent)throw new InvalidDataException("首次请求未返回 204");
    ct.ThrowIfCancellationRequested();
    r.First=Math.Max(1,(int)watch.ElapsedMilliseconds);r.FirstAt=DateTime.UtcNow;
   }else{
    var value=await Download(client,SpeedUrl,ct);
    ct.ThrowIfCancellationRequested();
    r.Speed=value;r.SpeedAt=DateTime.UtcNow;
   }
  }catch(OperationCanceledException){r.Error=cancel.IsCancellationRequested?"已取消测速":"测速超时";}
  catch(InvalidDataException e){r.Error=e.Message;}
  catch(Exception e)when(e is HttpRequestException or IOException or SocketException or ArgumentException or ObjectDisposedException or FormatException or OverflowException or KeyNotFoundException){
   r.Error="测速失败 · "+e.GetType().Name;
  }finally{
   if(routed&&!Closed){
    try{using var reset=new CancellationTokenSource(2000);await BindBenchmark("REJECT",reset.Token);}
    catch(Exception e)when(e is HttpRequestException or OperationCanceledException or ObjectDisposedException){if(!Closed)Log("未能复位独立测速通道 · "+e.GetType().Name);}
   }
   if(epoch!=networkEpoch)r.Clear();
   r.Running="";benchStop=null;
  }
 }
}

partial class Shell {
 DateTime nextDownload;
 int scheduledMinutes;
 Line scheduledLine;
 async void StartBenchmark(Engine engine,Line line,string mode){
  try{
   var task=engine.Benchmark(line,mode);
   Render();
   await task;
   if(mode=="download"&&scheduledLine==line)scheduledLine=null;
   if(mode=="download"&&engine==live&&line==engine.Routes[0].Active&&scheduledMinutes>0)
    nextDownload=DateTime.UtcNow.AddMinutes(scheduledMinutes);
  }catch(Exception e){if(!quitting)Log(Explain(e));}
  finally{if(!quitting&&engine==live)Render();}
 }
 void BenchmarkTick(Engine engine){
  if(smoke)return;
  var minutes=engine.Strategy.DownloadMinutes;
  var route=engine.Routes[0];
  var now=DateTime.UtcNow;
  bool allowed=minutes>0&&connectedNow&&Scene=="standard"&&!route.Paused&&route.Active!=null&&!route.Changing;
  if(scheduledLine!=null&&(!allowed||route.Active!=scheduledLine)){
   if(scheduledLine.Bench.Running=="download"&&engine.Lines.Contains(scheduledLine))engine.CancelBenchmark();
   scheduledLine=null;
  }
  if(scheduledMinutes!=minutes){
   scheduledMinutes=minutes;
   nextDownload=now.AddMinutes(minutes);
  }
  if(!allowed||busy||engine.SpeedBusy||engine.Scanning||now<nextDownload||!route.Active.Q.Ready(now))return;
  nextDownload=now.AddMinutes(minutes);
  scheduledLine=route.Active;
  StartBenchmark(engine,scheduledLine,"download");
 }
}
