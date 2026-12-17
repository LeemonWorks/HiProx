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
