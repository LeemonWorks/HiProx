using System.Net.Http.Json;
using System.Net.Sockets;

sealed class BenchReading {
 internal const int MinimumSampleBytes=1024*1024;
 internal static readonly TimeSpan DelayFreshness=TimeSpan.FromMinutes(10),SpeedFreshness=TimeSpan.FromHours(6);
 internal int TcpValue,FirstValue;
 internal int Tcp=>Fresh(DateTime.UtcNow,TcpAt,DelayFreshness)?TcpValue:0;
 internal int First=>Fresh(DateTime.UtcNow,FirstAt,DelayFreshness)?FirstValue:0;
 internal int Attempts,Passed,Epoch,AlternateMs;
 internal double? Median,LastSpeed;
 internal DateTime StandardAt;
 internal int DownloadFirst,FirstBytes,BodyMs,Bytes,LongestGap,TimedBytes;
 internal bool LowConfidence,DownloadFailed,DelayFailed,Tun;
 internal bool ExitKnown,ExitChecked,RetryDownload;
 internal string RecentExit;
 internal DateTime ExitAt;
 internal bool StableSample=>!LowConfidence&&TimedBytes>=256*1024&&BodyMs>=250&&LongestGap<=Math.Max(100,BodyMs/4);
 internal string LastOrigin="",Trend="";
 internal string DownloadOutcome="",SampleSource="",SampleNote="";
 internal int PreviousBytes;
 internal int TotalBytes=>PreviousBytes+Bytes;
 internal double? Speed=>CurrentSpeed(DateTime.UtcNow);
 internal string DownloadState=>DownloadOutcome!=""?DownloadOutcome:
  LowConfidence&&Speed is double speed?$"低置信 · {speed:F2} MB/s":"";
 internal double? CurrentSpeed(DateTime now)=>
  Running!="download"&&!DelayFailed&&!DownloadFailed&&Fresh(now,SpeedAt,SpeedFreshness)?LastSpeed:null;
 internal void StartDownload(int limit){
  TimedBytes=PreviousBytes=DownloadFirst=FirstBytes=BodyMs=Bytes=LongestGap=0;
  SampleSource=SampleNote=Trend="";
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
  ExitKnown=ExitChecked=RetryDownload=false;RecentExit=null;ExitAt=default;LastOrigin="";DelayFailed=false;
  TcpValue=FirstValue=Attempts=Passed=AlternateMs=0;Median=LastSpeed=null;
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
     alternateMs=current&&BenchReading.Fresh(now,r.StandardAt,BenchReading.DelayFreshness)?r.AlternateMs:0,
     referenceSpeed=current&&r.DelayFailed&&!r.DownloadFailed&&r.SpeedAt>=r.StandardAt&&BenchReading.Fresh(now,r.SpeedAt,BenchReading.SpeedFreshness)?r.LastSpeed:null,
     attempts=current?r.Attempts:0,passed=current?r.Passed:0,
     median=current&&BenchReading.Fresh(now,r.StandardAt,BenchReading.DelayFreshness)?r.Median:null,
     age=current?BenchReading.Age(now,r.StandardAt):-1,
      lowConfidence=current&&r.LowConfidence,lastSpeed=current?r.LastSpeed:null,
      exitChecked=current&&r.ExitChecked,exitKnown=current&&r.ExitKnown,trend=current?r.Trend:"",
      sampleSource=current?r.SampleSource:"",sampleNote=current?r.SampleNote:"",
      lastAge=current?BenchReading.Age(now,r.SpeedAt):-1,failed=current&&r.DownloadFailed,delayFailed=current&&r.DelayFailed,
     history=ShowBenchHistory(line)?SpeedHistory.Recent(line.Signature,now):Array.Empty<SpeedHistory.Row>()
    };
   }
  public void CancelBenchmark(){
   queueStop?.Cancel();
   benchStop?.Cancel();
  }

  internal static bool UnsteadyTransfer(int first,double firstMs,int rest,double restMs,int gap,int ms){
   if(gap>=1000&&gap>ms/2)return true;
   if(first<80*1024||rest<80*1024||firstMs<1||restMs<1)return false;
   double ratio=(first/firstMs)/(rest/restMs);
   return ratio>3||ratio<1d/3;
  }
  internal static bool CanCompleteWeakSample(int timedBytes,int elapsedMs,int requestMs)=>
   timedBytes is >=96*1024 and <128*1024&&elapsedMs<8500&&
   requestMs+elapsedMs*(128*1024d/timedBytes-1)<11000;
  internal static bool SampleReady(int bytes,int ms,int limit=SpeedBytes)=>bytes>=limit||
  ms>=1500&&bytes>=1048576||ms>=4000&&bytes>=262144||ms>=6000&&bytes>=32768||ms>=12000&&bytes>=8192;
  internal static async Task<double> ReadDownload(Stream stream,CancellationToken ct,BenchReading reading=null,Stopwatch request=null,int limit=SpeedBytes){
  reading??=new();
   var buf=new byte[Math.Min(65536,limit)];
   using var idle=CancellationTokenSource.CreateLinkedTokenSource(ct);
   var clock=new Stopwatch();
   int warmBytes=0;
   TimeSpan warmTime=default;
   // For short fast transfers, fit the arrival times across blocks to reduce timer rounding.
   int points=0;
   double sumX=0,sumY=0,sumXX=0,sumXY=0;
   int lastBlock=0,steadyStart=0,splitBytes=0;
   TimeSpan steadyTime=default,splitTime=default,weakSplit=default;
   int weakBytes=0;
    var bodyStart=Stopwatch.StartNew();
  while(true){
   idle.CancelAfter(reading.Bytes==0?12000:5000);
   int n;
   int block=Math.Min(buf.Length,limit-reading.Bytes);
   // Keep the warm-up boundary independent of TLS record sizes.
   if(reading.Bytes<65536)block=Math.Min(block,65536-reading.Bytes);
   try{n=await stream.ReadAsync(buf.AsMemory(0,block),idle.Token);}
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
     // Drop a short startup burst, but include all stalls in the sustained interval.
     if(warmBytes==0&&reading.Bytes==65536&&ms<=1500&&reading.Bytes<limit/2){
      warmBytes=reading.Bytes;warmTime=elapsed;
     }
     if(warmBytes>0&&reading.Bytes-lastBlock>=16384&&ms<=500){
      double x=reading.Bytes-warmBytes,y=(elapsed-warmTime).TotalSeconds;
      points++;sumX+=x;sumY+=y;sumXX+=x*x;sumXY+=x*y;lastBlock=reading.Bytes;
     }
     // Judge stability after the initial ramp, without dropping its time from the speed.
     if(weakBytes==0&&reading.Bytes>=160*1024){
      weakSplit=elapsed;weakBytes=reading.Bytes;
     }
     if(steadyStart==0&&reading.Bytes>=256*1024){
      steadyTime=elapsed;steadyStart=reading.Bytes;
     }
     if(splitBytes==0&&reading.Bytes>=512*1024){
      splitTime=elapsed;splitBytes=reading.Bytes;
     }
     if(SampleReady(reading.Bytes,ms,limit)){
      int timedBytes=reading.Bytes-Math.Max(reading.FirstBytes,warmBytes);
      if(limit>=BenchReading.MinimumSampleBytes&&reading.Bytes<limit&&ms>=4000&&ms<6000&&
         reading.Bytes<512*1024&&reading.DownloadFirst+ms<10000)continue;
      if(limit>=BenchReading.MinimumSampleBytes&&reading.Bytes<limit&&ms>=6000&&
         CanCompleteWeakSample(timedBytes,ms,reading.DownloadFirst+ms))continue;
      reading.TimedBytes=timedBytes;
      var duration=elapsed-warmTime;
      reading.LowConfidence=limit<BenchReading.MinimumSampleBytes||timedBytes<128*1024||duration.TotalMilliseconds<100;
      if(!reading.LowConfidence&&ms>=600){
       double firstMs=(splitTime-steadyTime).TotalMilliseconds,restMs=(elapsed-splitTime).TotalMilliseconds;
       int firstCount=splitBytes-steadyStart,restCount=reading.Bytes-splitBytes;
       if(restCount<128*1024&&weakBytes>0){
        firstCount=weakBytes-Math.Max(warmBytes,reading.FirstBytes);restCount=reading.Bytes-weakBytes;
        firstMs=(weakSplit-warmTime).TotalMilliseconds;restMs=(elapsed-weakSplit).TotalMilliseconds;
       }
       if(UnsteadyTransfer(firstCount,firstMs,restCount,restMs,reading.LongestGap,ms)){
        reading.LowConfidence=true;
        reading.SampleNote="传输波动较大，仅供参考";
       }
      }
      if(!reading.LowConfidence&&ms<=500&&points>=16&&reading.LongestGap<=25){
       double slope=(points*sumXY-sumX*sumY)/(points*sumXX-sumX*sumX);
       if(slope>0&&Math.Abs(slope*timedBytes/duration.TotalSeconds-1)<0.08)
        return 1e-6/slope;
      }
       return timedBytes>0&&duration.TotalMilliseconds>=1?timedBytes/1_000_000d/duration.TotalSeconds:
       reading.Bytes/1_000_000d/Math.Max(.001,(request??bodyStart).Elapsed.TotalSeconds);
    }
  }
 }
  internal static async Task<double> Download(HttpClient client,string url,CancellationToken ct,BenchReading reading,int limit=SpeedBytes,bool range=false,OriginLimits limits=null,int origin=0,bool deferSlowHeaders=false){
  using var request=new HttpRequestMessage(HttpMethod.Get,url);
  if(range)request.Headers.Range=new(0,limit-1);
  request.Headers.CacheControl=new(){NoCache=true,NoStore=true};
  request.Headers.AcceptEncoding.ParseAdd("identity");
  var elapsed=Stopwatch.StartNew();
  using var headers=deferSlowHeaders?CancellationTokenSource.CreateLinkedTokenSource(ct):null;
  headers?.CancelAfter(5500);
  using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,headers?.Token??ct);
  headers?.CancelAfter(Timeout.Infinite);
   if((int)response.StatusCode==429){
    limits?.Pause(origin,response.Headers.RetryAfter);
    throw new InvalidDataException("测速源限流 HTTP 429");
   }
   var contentRange=response.Content.Headers.ContentRange;
   if((int)response.StatusCode>=500)throw new HttpRequestException("测速源返回 HTTP "+(int)response.StatusCode,null,response.StatusCode);
   if(response.StatusCode!=(range?HttpStatusCode.PartialContent:HttpStatusCode.OK))
    throw new InvalidDataException("测速源返回 HTTP "+(int)response.StatusCode);
   if(range&&(contentRange?.From!=0||contentRange.To!=limit-1||contentRange.Unit!="bytes")||string.Equals(response.Content.Headers.ContentType?.MediaType,"text/html",StringComparison.OrdinalIgnoreCase)||
      response.Content.Headers.ContentEncoding.Any(x=>!x.Equals("identity",StringComparison.OrdinalIgnoreCase))||
      response.Content.Headers.ContentLength is long size&&size!=limit)
   throw new InvalidDataException("测速文件响应异常，未更新速度");
  using var stream=await response.Content.ReadAsStreamAsync(ct);
   return await ReadDownload(stream,ct,reading,elapsed,limit);
 }
 const string AlternateDownload="https://lil1-rbx.speedtest.network.ovh.net/files/100Mb.dat";
 const string SingaporeDownload="https://sin1-sgp.speedtest.network.ovh.net/files/100Mb.dat";
 const string HetznerDownload="https://fsn1-speed.hetzner.com/100MB.bin";
 // Hetzner and custom files require an explicit selection.
 const int AutomaticSources=3;
 internal static readonly string[] DownloadNames={"Cloudflare","OVHcloud","OVHcloud 新加坡","Hetzner","自定义"};
 readonly Dictionary<string,OriginLimits> downloadLimits=new();
 internal sealed class OriginLimits {
  readonly long[] until=new long[DownloadNames.Length];
  readonly int[] backoff=Enumerable.Repeat(30,DownloadNames.Length).ToArray();
  internal bool Tracking=>backoff.Any(b=>b>30);
  internal bool Active=>until.Any(t=>t>Environment.TickCount64);
  internal void Merge(OriginLimits other){
   for(int i=0;i<until.Length;i++)if(other.Cooling(i)){
    until[i]=Math.Max(until[i],other.until[i]);
    backoff[i]=Math.Max(backoff[i],other.backoff[i]);
   }
  }
  internal bool Expired=>until.All(t=>t<=Environment.TickCount64-120000);
  internal void Success(int origin)=>backoff[origin]=30;
  internal bool Cooling(int origin)=>Environment.TickCount64<until[origin];
  internal void Pause(int origin,System.Net.Http.Headers.RetryConditionHeaderValue retry){
   var wait=retry?.Delta??(retry?.Date-DateTimeOffset.UtcNow)??TimeSpan.FromSeconds(backoff[origin]);
   backoff[origin]=Math.Min(120,backoff[origin]*2);
   until[origin]=Environment.TickCount64+(long)Math.Clamp(wait.TotalMilliseconds,1000,TimeSpan.FromDays(1).TotalMilliseconds);
  }
 }
 internal static string ExitKey(string ip,string signature){
  if(!IPAddress.TryParse(ip,out var addr))return "line:"+signature;
  return (addr.IsIPv4MappedToIPv6?addr.MapToIPv4():addr).ToString();
 }
 async Task<string> LookupExit(HttpClient client,CancellationToken ct){
  string ip=null;
  using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
  stop.CancelAfter(2800);
  try{
   using var response=await client.GetAsync(CheckUrl,HttpCompletionOption.ResponseHeadersRead,stop.Token);
   if(response.StatusCode==HttpStatusCode.OK){
    using var body=await response.Content.ReadAsStreamAsync(stop.Token);
    var buffer=new byte[64];
    int n=0;
    while(n<buffer.Length){
     int got=await body.ReadAsync(buffer.AsMemory(n),stop.Token);
     if(got==0){ip=Encoding.ASCII.GetString(buffer,0,n).Trim();break;}
     n+=got;
    }
   }
  }catch(Exception e)when(e is HttpRequestException or IOException or OperationCanceledException){
   ct.ThrowIfCancellationRequested();
  }
  ct.ThrowIfCancellationRequested();
  return ip;
 }
 async Task<OriginLimits> LimitsFor(HttpClient client,Line line,string custom,CancellationToken ct){
  var r=line.Bench;
  var key=r.RecentExit;
  if(key==null||!BenchReading.Fresh(Now,r.ExitAt,TimeSpan.FromSeconds(60))){
   key=ExitKey(await LookupExit(client,ct),line.Signature);
   if(!key.StartsWith("line:",StringComparison.Ordinal)){r.RecentExit=key;r.ExitAt=Now;}
  }
  r.ExitChecked=true;
  line.Bench.ExitKnown=!key.StartsWith("line:",StringComparison.Ordinal);
  if(custom!="")key+="|"+new Uri(custom).Authority;
  if(downloadLimits.Count>=128){
   foreach(var k in downloadLimits.Where(p=>p.Value.Expired).Select(p=>p.Key).ToArray())downloadLimits.Remove(k);
   if(downloadLimits.Count>=4096&&!downloadLimits.ContainsKey(key))downloadLimits.Remove(downloadLimits.Keys.First());
  }
  if(!downloadLimits.TryGetValue(key,out var limits))downloadLimits[key]=limits=new();
  return limits;
 }
 internal int PreferredSource(BenchReading r){
  int index=Array.IndexOf(DownloadNames,r.LastOrigin);
  return index>0&&index<AutomaticSources&&BenchReading.Fresh(Now,r.SpeedAt,BenchReading.SpeedFreshness)?index:0;
 }
 internal static async Task<double> SampleDownload(HttpClient client,BenchReading r,int limit,CancellationToken ct,OriginLimits limits=null,string choice="自动",string custom="",int preferred=0,bool adaptive=false,bool defer=false,bool retry=false){
  limits??=new();
  ct.ThrowIfCancellationRequested();
  r.StartDownload(limit);r.RetryDownload=false;
  int chosen=Array.IndexOf(DownloadNames,choice);
  if(chosen<0&&choice!="自动")throw new InvalidDataException("未知下载测速源");
  int[] order=chosen>=0?new[]{chosen}:Enumerable.Range(0,AutomaticSources).Select(i=>(preferred+i)%AutomaticSources).ToArray();
  var available=order.Where(i=>!limits.Cooling(i)).ToArray();
  if(available.Length==0){
   r.SampleNote=chosen<0?"可选测速源均在限流，请稍后重试":choice+" 限流中，请稍后重试";
   throw new InvalidDataException(r.SampleNote);
  }
  int spent=0;
  var errors=new List<string>();
  var clock=Stopwatch.StartNew();
  const int mib=SpeedBudget.MiB;
  double? first=null;
  int primary=-1;
  // Try other sources only before a valid result. Repeat the same source for comparability.
  for(int attempt=0;attempt<3;attempt++){
   int remaining=22000-(int)clock.ElapsedMilliseconds;
   int allowance=limit-spent;
   if(remaining<1000||allowance<=0)break;
   bool repeat=first.HasValue;
   bool cross=repeat&&attempt==2&&available.Length>1&&primary==available[0]&&limit>=3*mib&&allowance>=mib;
   int origin=cross?available[1]:repeat?primary:available[attempt%available.Length];
   if(limits.Cooling(origin)||(!repeat&&attempt>=available.Length&&available.Length>1))break;
   if(!repeat&&available.Length==1&&attempt>1)break;
   int reserve=limit>=3*mib&&available.Length>1&&attempt<2&&(attempt==0||repeat)?mib:0;
   int size=!repeat&&allowance>=2*mib?(allowance-reserve)/2:allowance-reserve;
   var sample=repeat?new BenchReading():r;
   sample.StartDownload(size);
   sample.PreviousBytes=spent;
   sample.SampleSource=DownloadNames[origin];
   using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
   deadline.CancelAfter(Math.Min(remaining,repeat?6000:attempt==0?12500:attempt==1?6000:4000));
   try{
    string url=origin switch{
     0=>FormattableString.Invariant($"https://speed.cloudflare.com/__down?bytes={size}"),
     1=>AlternateDownload,2=>SingaporeDownload,3=>HetznerDownload,_=>custom
    };
    double speed=await Download(client,url,deadline.Token,sample,size,origin!=0,limits,origin,defer&&!repeat);
    ct.ThrowIfCancellationRequested();
    limits.Success(origin);
    if(sample.SampleNote!="")errors.Add(sample.SampleNote);
    if(cross){
     errors.Add($"{sample.SampleSource} 对照 {speed:F2} MB/s"+(sample.LowConfidence?"（参考）":""));
     if(!sample.LowConfidence&&Math.Max(speed,first.Value)>3*Math.Min(speed,first.Value)){
      r.LowConfidence=true;errors.Add("跨站差异较大，仅供参考");
     }
     break;
    }
    if(repeat){
     if(sample.LowConfidence)errors.Add("同源复测样本不足");
     else if(r.LowConfidence){
      r.LowConfidence=false;first=speed;errors.Add("采用同源复测值");
     }else{
      double ratio=Math.Max(speed,first.Value)/Math.Min(speed,first.Value);
      errors.Add($"同源复测 {speed:F2} MB/s");
      if(ratio>2){r.LowConfidence=true;errors.Add("两次差异过大，仅供参考");}
      // Weight by sustained transfer time. The two reads need not have equal sizes.
      else first=(r.TimedBytes+sample.TimedBytes)/(r.TimedBytes/first.Value+sample.TimedBytes/speed);
     }
     if(reserve>0&&clock.ElapsedMilliseconds<17000)continue;
     break;
    }
    first=speed;primary=origin;
    if(origin!=order[0]&&errors.Count==0)errors.Add(r.ExitKnown?"同出口测速源限流，已换源":"当前线路测速源限流，已换源");
    if(attempt>0)errors.Add("换源或重试成功");
    if(adaptive&&r.StableSample){errors.Add("首轮平稳");break;}
    if(allowance<2*mib||attempt>=2||clock.ElapsedMilliseconds>=14000)break;
   }catch(Exception ex)when(ex is OperationCanceledException or IOException or HttpRequestException or InvalidDataException){
    ct.ThrowIfCancellationRequested();
    var reason=ex switch{
     InvalidDataException=>ex.Message,
     HttpRequestException {StatusCode:not null} http=>http.Message,
     OperationCanceledException=>"请求超时",
     HttpRequestException h when h.InnerException is System.Security.Authentication.AuthenticationException=>"TLS 握手失败",
     _=>sample.Bytes==0?"未收到正文，连接失败":"正文传输中断"
    };
    errors.Add((cross?"对照未完成 · ":repeat?"同源复测未完成 · ":"")+sample.SampleSource+" "+reason);
    if(repeat||available.Length==1&&ex is InvalidDataException)break;
    if(defer){r.RetryDownload=allowance-sample.Bytes>=128*1024;break;}
    if(retry&&(available.Length==1||attempt>=1))break;
   }finally{
    spent+=sample.Bytes;
    if(sample!=r)r.PreviousBytes+=sample.Bytes;
   }
  }
  r.SampleNote=string.Join("；",errors);
  if(first.HasValue)return first.Value;
  throw new InvalidDataException("下载未确认 · "+r.SampleNote);
 }
 internal static int DelayTimeout(string type,int recent,int max){
  if(recent<=0)return max;
  int floor=type=="vless"?6:type is "hysteria2" or "tuic"?5:type=="anytls"?4:3;
  return Math.Min(max,Math.Max(floor,(int)Math.Ceiling(1+recent*0.005)));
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
   // Delay probes use per-node API calls. Only the routed stages own the shared benchmark port.
   bool parallelDelay=queueOwner!=null&&mode=="standard";
   if(!parallelDelay)benchStop=cancel;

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
   if(mode=="download"){measuringDownload=true;r.ExitKnown=r.ExitChecked=r.RetryDownload=false;r.StartDownload(bytes);}
   if(mode=="tcp")r.TcpAt=default;
   if(mode=="first")r.FirstAt=default;
   if(mode=="standard"){
    r.Attempts=r.Passed=r.AlternateMs=0;r.Median=null;r.StandardAt=default;
   }
   var delaySamples=mode=="standard"?new List<int>(3):null;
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
     var samples=delaySamples;
     bool screen=parallelDelay&&(queueQuick||queueSmart);
     int streak=line.ProbeEpoch==networkEpoch&&BenchReading.Fresh(Now,line.Q.LastAt,TimeSpan.FromMinutes(2))?line.Q.ConsecutiveSuccesses:0;
     for(int i=0;i<3;i++){
      int recent=samples.Count>0?samples.Max():line.Q.LastMs;
      int configured=Math.Clamp(Pref.TimeoutSeconds,2,8);
      int seconds=streak>=2&&samples.Count==i?DelayTimeout(line.Type,recent,configured):configured;
      var measured=await MeasureDelay(line,url,seconds,ct,verifyStatus:true);
      ct.ThrowIfCancellationRequested();
      if(measured is not int ms)throw new InvalidDataException("内核测速接口未返回有效结果，请检查内核运行状态");
      r.Attempts++;
      if(ms>0){samples.Add(ms);streak++;}
      r.Passed=samples.Count;
      if(screen&&i==0&&ms<=0&&(queueSmart||line.Type=="vless"))break;
      if(screen&&i==1&&(samples.Count==0||ConsistentDelays(samples)))break;
     }
     r.Median=BenchReading.SampleMedian(samples);r.StandardAt=Now;
     if(r.Passed!=r.Attempts)r.Error=$"统一延迟仅成功 {r.Passed}/{r.Attempts} 次";
     return default;
   }
   // Finish the local selector write before resetting it, even when the caller cancels.
   ct.ThrowIfCancellationRequested();
   using(var binding=new CancellationTokenSource(2000))await BindBenchmark(line.Id,binding.Token);
   ct.ThrowIfCancellationRequested();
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
    var source=queueOwner!=null?queueSource:Pref.DownloadSource;
    var custom=source=="自定义"?(queueOwner!=null?queueCustom:Pref.DownloadUrl):"";
    double value;
    if(SpeedUrl!=null)value=await Download(client,SpeedUrl,ct,r,bytes);
    else{
     // Only a cooling origin needs an exit lookup. Keep the route bound until a new 429 is attributed.
     bool check=downloadLimits.Values.Any(x=>x.Tracking&&!x.Expired);
     var limits=check?await LimitsFor(client,line,custom,ct):new OriginLimits();
     bool adaptive=queueOwner!=null&&queueSmart;
     int preferred=retryOrigin>=0&&adaptive?retryOrigin:PreferredSource(r);
     try{
      value=await SampleDownload(client,r,bytes,ct,limits,source,custom,preferred,adaptive,
       adaptive&&downloadTotal>1&&!retrying,adaptive&&retrying);
     }finally{
      if(!check&&limits.Active&&!ct.IsCancellationRequested)
       (await LimitsFor(client,line,custom,ct)).Merge(limits);
     }
    }
    string origin=r.SampleSource=="自定义"?custom:r.SampleSource;
    if(!r.LowConfidence&&r.LastSpeed>0&&r.LastOrigin==origin&&BenchReading.Fresh(Now,r.SpeedAt,BenchReading.SpeedFreshness))
     r.Trend=$"上次 {r.LastSpeed:F2} MB/s · 变化 {(value/r.LastSpeed.Value-1)*100:+0;-0;0}%";
    r.LastOrigin=r.LowConfidence?"":origin;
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
    if(mode=="download")transferred=r.TotalBytes;
    if(queueOwner!=null)queueBytes+=transferred;
    valid=!Closed&&epoch==networkEpoch&&tun==TunOn&&settings.TestUrl==Strategy.TestUrl&&
     settings.AlternateUrl==Strategy.AlternateUrl&&defaultUrl==TestUrl;
    if(!valid){
     r.Clear();
     r.Error="检测环境已变化，请重新测速";
    }else if(mode=="standard"&&!cancel.IsCancellationRequested){
     r.DelayFailed=r.Passed==0&&r.Attempts>0;
     if(r.StandardAt==default){
      r.StandardAt=Now;
      r.Median=BenchReading.SampleMedian(delaySamples);
     }
    }else if(mode=="download"){
     r.DownloadFailed=downloaded==null;
     if(downloaded!=null){r.LastSpeed=downloaded;r.SpeedAt=downloadedAt;}
     else r.DownloadOutcome=cancel.IsCancellationRequested?"已取消":r.Bytes>0?"中断":"失败";
    }
    if(mode=="download")measuringDownload=false;
    r.Running="";if(!parallelDelay)benchStop=null;
    if(valid&&mode=="standard"&&r.StandardAt!=default&&r.Attempts>0)
     RecordSpeedHistory(line,r.StandardAt,r.Attempts,r.Passed,r.Median,null);
    if(valid&&mode=="download"&&!r.RetryDownload&&(downloaded!=null||!cancel.IsCancellationRequested))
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
  nextDownload=now.AddMinutes(Math.Min(minutes,1));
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
    if(limit==0){nextDownload=DateTime.UtcNow.AddMinutes(minutes);NotifyAutoBudget(day);break;}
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
    if(line==main)nextDownload=DateTime.UtcNow.AddMinutes(minutes);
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
