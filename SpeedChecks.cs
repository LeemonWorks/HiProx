#if QA_BUILD
static class SpeedChecks {
 internal static async Task Run(){
  var probes=new Engine.ProbeBudget();
  Require(probes.Limit(24)==2,"initial batch cap");
  for(int i=0;i<4;i++)probes.Observe(true,24);
  Require(probes.Limit(24)==3&&probes.Limit(2)==2,"healthy growth and configured ceiling");
  for(int i=0;i<4;i++)probes.Observe(i>=2,24);
  Require(probes.Limit(24)==1,"slow/failed sample backoff");
  probes.Reset();
  Require(probes.Limit(24)==2,"reset on a new scan");

  var queue=new SpeedProbeQueue<string>(id=>id);
  foreach(var id in new[]{"a","b","c","d","e","f"})queue.Add(id);
  Require(queue.Take(new[]{"f"})=="f","first viewport promoted");
  Require(queue.Take(new[]{"e"})=="e","viewport change used by the next dispatch");
  Require(queue.Take(new[]{"e","d"})=="d","dispatched nodes are not repeated");
  Require(queue.Take(new[]{"c"})=="a","FIFO admission after three promotions");
  Require(queue.Take(new[]{"c"})=="c"&&queue.Take(Array.Empty<string>())=="b"&&queue.Count==0,"queue drains");

  var prior=new BenchReading{LastSpeed=3,SpeedAt=DateTime.UtcNow};
  Require(prior.Speed==3,"fresh speed");
  prior.DelayFailed=true;
  Require(prior.Speed==null&&prior.LastSpeed==3,"failed delay suppresses old speed, retaining history");

  const int count=7;
  int limit=SpeedBudget.Share(1,count);
  Require(limit*count<=SpeedBudget.MiB&&(limit+1)*count>SpeedBudget.MiB,"budget split never rounds up");
  Require(SpeedBudget.Bytes(0)==SpeedBudget.MiB&&SpeedBudget.Bytes(99)==32*SpeedBudget.MiB,"budget boundaries");
  foreach(int cap in new[]{50,100,300,1250}){
   long bytes=SpeedBudget.AutoBytes(cap);
   Require(bytes==(long)cap*SpeedBudget.MiB,"automatic MiB conversion");
   Require(SpeedBudget.AutoAllowance(cap,bytes-1)==1&&SpeedBudget.AutoAllowance(cap,bytes)==0,"daily allowance stops at the cap");
  }
  Require(SpeedBudget.AutoBytes(0)==100L*SpeedBudget.MiB&&
   SpeedBudget.AutoAllowance(100,0)==Engine.SpeedBytes,"automatic default and per-download cap");
  Require(BenchReading.SampleMedian(new(){120,60,80})==80&&BenchReading.SampleMedian(new(){80,61})==70.5&&
   BenchReading.SampleMedian(new())==null,"manual delay medians");
  using var source=new MemoryStream(new byte[limit+100]);
  var reading=new BenchReading();
  double speed=await Engine.ReadDownload(source,CancellationToken.None,reading,limit:limit);
  Require(speed>0&&reading.Bytes==limit&&source.Position==limit,"sample stops at the exact byte cap");
  Require(reading.FirstBytes>0&&reading.LowConfidence,"a small budget share is low confidence");
  var now=new DateTime(2026,1,2,0,0,0,DateTimeKind.Utc);
  reading.LastSpeed=speed;reading.SpeedAt=now;
  Require(reading.CurrentSpeed(now)==speed,"successful speed is available");
  Require(reading.CurrentSpeed(now.AddHours(7))==null&&reading.LastSpeed==speed,"expired speed is historical only");
  reading.StartDownload(limit);reading.DownloadFailed=true;
  Require(reading.CurrentSpeed(now)==null&&reading.LastSpeed==speed&&reading.SpeedAt==now,"failure preserves previous success");

  await CheckSources();
  var day=new SpeedHistory.DaySample{Day=now};
  day.Add(3,2,70.5,null);
  day.Add(1,1,null,12.5);
  day.Add(1,0,null,null);
  var row=day.Summary();
  Require(row.day=="2026-01-02"&&row.ms==70.5&&row.speed==12.5&&row.success==60,"daily history aggregates valid samples and failures");

  using var stop=new CancellationTokenSource();
  using var waiting=new WaitingBody();
  var cancelled=Engine.ReadDownload(waiting,stop.Token,limit:limit);
  stop.Cancel();
  try{await cancelled;throw new InvalidOperationException("cancelled stream completed");}
  catch(OperationCanceledException)when(stop.IsCancellationRequested){}
 }

 static async Task CheckSources(){
  const int mib=SpeedBudget.MiB;
  var probe=new BenchReading();
  var handler=new SourceFixture();
  using var client=new HttpClient(handler);
  Require(Engine.ConsistentDelays(new(){90,105})&&!Engine.ConsistentDelays(new(){90,145})&&!Engine.ConsistentDelays(new(){90}),"screen two agreeing successes only");
  Require(Engine.UnsteadyTransfer(96*1024,400,128*1024,3100,300,3500)&&
   !Engine.UnsteadyTransfer(96*1024,1500,128*1024,2000,300,3500),"compare weak transfer segments");
  Require(Engine.UnsteadyTransfer(mib/4,100,mib/2,950,100,1050)&&Engine.UnsteadyTransfer(mib/4,400,mib/4,420,1700,3000)&&
   !Engine.UnsteadyTransfer(mib/4,900,mib/2,1700,160,2600),"reject burst or stall, retain sustained slow transfers");
  Require(Engine.CanCompleteWeakSample(100*1024,6000,7000)&&!Engine.CanCompleteWeakSample(100*1024,6000,10500)&&
   !Engine.CanCompleteWeakSample(90*1024,6000,6200)&&!Engine.CanCompleteWeakSample(128*1024,6000,7000),"extend only near-complete weak samples with time left");
  var steady=new BenchReading{TimedBytes=mib,BodyMs=480,LongestGap=75};
  Require(steady.StableSample,"steady download");
  steady.LongestGap=220;
  Require(!steady.StableSample,"repeat after stalls");
  try{await Engine.SampleDownload(client,probe,mib,default,adaptive:true,defer:true);throw new Exception("expected deferred retry");}
  catch(InvalidDataException){Require(probe.RetryDownload&&handler.Calls==1&&probe.TotalBytes==0,"leave failed attempt for queue tail");}
  handler.Calls=0;
  await Engine.SampleDownload(client,probe,mib,default);
  Require(!probe.RetryDownload,"clear retry after next measurement");
  Require(handler.Calls==2&&probe.SampleSource=="OVHcloud"&&probe.TotalBytes==mib&&probe.SampleNote.Contains("503"),"retry another origin");
  handler.Calls=0;
  try{await Engine.SampleDownload(client,probe,mib,default,choice:"OVHcloud",adaptive:true,defer:true);throw new Exception("transient response accepted");}
  catch(InvalidDataException){Require(handler.Calls==1&&probe.RetryDownload&&probe.SampleNote.Contains("503"),"retry transient pinned source at tail");}
  await Engine.SampleDownload(client,probe,mib,default,choice:"OVHcloud",adaptive:true,retry:true);
  Require(handler.Calls==2&&probe.SampleSource=="OVHcloud"&&probe.TotalBytes==mib,"same source retry");
  handler.Calls=0;handler.MalformedRange=true;
  await Engine.SampleDownload(client,probe,mib,default);
  Require(handler.Calls==3&&probe.SampleSource=="OVHcloud 新加坡"&&probe.TotalBytes==mib,"reject wrong range and recover");
  handler.Calls=0;handler.MalformedRange=false;handler.FailFirst=false;
  await Engine.SampleDownload(client,probe,mib*2,default);
  Require(handler.Calls==2&&probe.TotalBytes==mib*2&&probe.SampleNote.Contains("同源"),"repeat within budget");
  handler.Calls=0;
  await Engine.SampleDownload(client,probe,3*mib,default);
  Require(handler.Calls==3&&probe.TotalBytes==3*mib&&probe.SampleNote.Contains("对照"),"cross-check within budget");
  handler.Calls=0;
  await Engine.SampleDownload(client,probe,mib,default,choice:"Hetzner");
  Require(handler.Calls==1&&probe.SampleSource=="Hetzner","fixed download source");
  handler.Calls=0;
  await Engine.SampleDownload(client,probe,mib,default,choice:"自定义",custom:"https://example.com/test.bin");
  Require(handler.Calls==1&&probe.SampleSource=="自定义","custom download source");
  foreach(var invalid in new[]{"http://test.invalid/data","https://user:pw@test.invalid/data","https://localhost/","https://test.invalid/data#private"}){
   try{new Pref{DownloadSource="自定义",DownloadUrl=invalid}.ValidateDownloadSource();throw new Exception("invalid URL accepted");}
   catch(InvalidDataException){}
  }
  Require(Engine.ExitKey("192.0.2.1","a")==Engine.ExitKey("::ffff:192.0.2.1","b")&&
   Engine.ExitKey(null,"a")!=Engine.ExitKey(null,"b"),"group confirmed exits only");
  Require(Engine.DelayTimeout("anytls",100,8)==4&&Engine.DelayTimeout("hysteria2",100,8)==5&&
   Engine.DelayTimeout("vless",100,8)==6&&Engine.DelayTimeout("ss",0,8)==8&&Engine.DelayTimeout("ss",6000,3)==3,"adaptive delay respects cap");
  handler.Calls=0;handler.Truncate=true;
  await Engine.SampleDownload(client,probe,mib,default);
  Require(handler.Calls==2&&probe.TotalBytes==mib&&probe.Bytes==mib-16384&&probe.LowConfidence,"partial transfer charged once");
  handler.Calls=0;handler.Truncate=false;handler.Throttled=true;
  var limits=new Engine.OriginLimits();
  await Engine.SampleDownload(client,probe,mib,default,limits);
  var exitLimits=new Engine.OriginLimits();
  exitLimits.Merge(limits);
  Require(exitLimits.Tracking&&exitLimits.Cooling(0)&&!exitLimits.Cooling(1)&&!new Engine.OriginLimits().Cooling(0),"transfer first throttle to correct exit and source only");
  Require(handler.Calls==2&&probe.SampleSource=="OVHcloud"&&limits.Cooling(0)&&probe.SampleNote.Contains("429"),"rate limit fallback");
  handler.Calls=0;
  await Engine.SampleDownload(client,probe,mib,default,limits);
  Require(handler.Calls==1&&probe.SampleSource=="OVHcloud"&&probe.SampleNote.Contains("限流"),"skip cooling origin");
  handler.Calls=0;
  try{await Engine.SampleDownload(client,probe,mib,default,limits,"Cloudflare");throw new Exception("pin ignored");}
  catch(InvalidDataException){Require(handler.Calls==0,"do not switch on fixed origin");}
  handler.ThrottleBoth=true;
  try{await Engine.SampleDownload(client,probe,mib,default,limits);throw new Exception("both limited");}
  catch(InvalidDataException){Require(limits.Cooling(1)&&limits.Cooling(2)&&!limits.Cooling(3)&&handler.Calls==2,"no retry while both limited");}
  handler.Calls=0;
  try{await Engine.SampleDownload(client,probe,mib,default,limits);throw new Exception("cooldown ignored");}
  catch(InvalidDataException){Require(handler.Calls==0&&probe.TotalBytes==0,"both limited without traffic");}
  Require(Engine.SampleReady(mib,1500)&&!Engine.SampleReady(mib,1499)&&Engine.SampleReady(mib/4,4000),"adaptive time and volume");
  using var cancelled=new CancellationTokenSource();
  cancelled.Cancel();
  try{await Engine.SampleDownload(client,probe,mib,cancelled.Token);throw new InvalidOperationException("cancel ignored");}
  catch(OperationCanceledException){Require(handler.Calls==0,"cancel before retry");}
 }
 sealed class SourceFixture:HttpMessageHandler {
  public int Calls;
  public bool FailFirst=true,MalformedRange,Truncate,Throttled,ThrottleBoth;
  protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
   Calls++;
   if(ThrottleBoth||Throttled&&request.Headers.Range==null){
    var limited=new HttpResponseMessage(HttpStatusCode.TooManyRequests);
    limited.Headers.RetryAfter=new(TimeSpan.FromSeconds(40));
    return Task.FromResult(limited);
   }
   if(Calls==1&&FailFirst)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
   var range=request.Headers.Range?.Ranges.Single();
   int length=range==null?SpeedBudget.MiB:(int)range.To.Value+1;
   var response=new HttpResponseMessage(range==null?HttpStatusCode.OK:HttpStatusCode.PartialContent);
   response.Content=new ByteArrayContent(new byte[Calls==1&&Truncate?16384:length]);
   response.Content.Headers.ContentLength=length;
   if(range!=null)response.Content.Headers.ContentRange=new(MalformedRange&&Calls==2?1:0,length-1,length*2);
   return Task.FromResult(response);
  }
 }
 sealed class WaitingBody:MemoryStream {
  public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken cancellationToken=default){
   await Task.Delay(Timeout.Infinite,cancellationToken);
   return 0;
  }
 }
 static void Require(bool condition,string message){
  if(!condition)throw new InvalidOperationException("Speed checks: "+message);
 }
}
#endif
