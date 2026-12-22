static class SpeedBudget {
 internal const int MiB=1024*1024,DefaultMiB=8,MinMiB=1,MaxMiB=32,MaxDownloadSelection=1024;
 internal static int Normalize(int value)=>Math.Clamp(value,MinMiB,MaxMiB);
 internal static int Bytes(int value)=>Normalize(value)*MiB;
 internal static int Share(int value,int count)=>Bytes(value)/count;
 internal static int NormalizeAuto(int value)=>value>0?Math.Min(value,102400):100;
 internal static long AutoBytes(int value)=>(long)NormalizeAuto(value)*MiB;
 internal static int AutoAllowance(int value,long used)=>(int)Math.Clamp(AutoBytes(value)-used,0,Engine.SpeedBytes);
}

partial class Engine {
 internal readonly Guid LineSession=Guid.NewGuid();
 CancellationTokenSource queueStop;
 int queueBudget,queueTotal,queueDone,queueFailed,queuePartial,queueBytes;
 int delayDone,confirmTotal,confirmDone,downloadTotal,downloadDone,manualParallel,successfulDownloads;
 Line queueActive;
 bool queueInterrupted,userCancelled;
 int insufficient,queueLimit,queuePer,quicActive,delayCapacity;
 DateTime queueStarted,queueEnded;
 readonly Dictionary<string,object> queueResults=new();
 internal object LastResults(int generation){
  lock(queueResults)return new{kind="speedResults",generation,started=queueStarted,rows=new Dictionary<string,object>(queueResults)};
 }
 bool queueCancelled,queueSmart,queueQuick,queueBaseline,retrying;
 int retryOrigin=-1;
 string queueSource,queueCustom;
 internal static bool ConsistentDelays(List<int> samples)=>samples.Count==2&&
  Math.Abs(samples[0]-samples[1])<=Math.Max(20,Math.Min(samples[0],samples[1])/5);
 readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> queueStages=new();
 internal void CancelSpeedQueue(){userCancelled=true;queueStop?.Cancel();}

 internal object SpeedState()=>new{
  hy2=quicActive,capacity=delayCapacity,per=queuePer,interrupted=queueInterrupted,insufficient,limit=queueLimit,started=queueStarted,ended=queueEnded,
  baseline=queueBaseline,source=queueSource,retrying,total=queueTotal,done=queueDone,failed=queueFailed,partial=queuePartial,
  bytes=queueBytes+(measuringDownload?queueActive?.Bench.TotalBytes??0:0),active=queueActive?.Id,
   running=queueStop!=null,cancelling=queueStop?.IsCancellationRequested==true,cancelled=queueCancelled,smart=queueSmart,quick=queueQuick,stages=queueStages,
  delayDone,confirmTotal,confirmDone,downloadTotal,downloadDone,successfulDownloads,budget=queueBudget,
  parallel=queueStop!=null?manualParallel+(queueActive!=null?1:0):Scanning?BatchLimit:background.Limit(BackgroundLimit)
 };

 internal async Task RunSpeedQueue(IReadOnlyList<string> ids,Action changed,bool smart=false,bool quick=false,int onceMiB=0,bool baseline=false,int perMiB=0){
  if(SpeedBusy||Dead||!CheckOnline())throw new InvalidDataException("测速通道正忙或节点不可用");
  if(ids==null||ids.Count<1||ids.Count>Lines.Count)throw new InvalidDataException("请选择当前列表内的线路");
  var selected=ids.ToHashSet(StringComparer.Ordinal);
  var eligible=Lines.Where(l=>!l.Excluded&&selected.Contains(l.Id)).ToDictionary(l=>l.Id,StringComparer.Ordinal);
  var targets=ids.Distinct(StringComparer.Ordinal).Select(id=>id!=null?eligible.GetValueOrDefault(id):null).ToArray();
  if(targets.Any(l=>l==null))throw new InvalidDataException("所选线路已更新，请重新选择");
  int budget=SpeedBudget.Normalize(SpeedBudgetMiB);
  if(!quick&&targets.Length>SpeedBudget.MaxDownloadSelection)throw new InvalidDataException("下载测速请分组进行，每组最多 1024 条");
  if(!quick&&targets.Length>budget){
   if(onceMiB!=targets.Length)throw new InvalidDataException("下载预算不足，每条至少需 1 MiB，请减少所选线路或调整预算");
   budget=onceMiB;
  }
  if(perMiB is not (0 or 1 or 2 or 5))throw new InvalidDataException("单条预算无效");
  if(!quick&&perMiB!=0)budget=Math.Min(budget,targets.Length*perMiB);
  using var stop=CancellationTokenSource.CreateLinkedTokenSource(checkStop.Token);
  queueBaseline=baseline&&!smart&&!quick;
  queueSource=queueBaseline&&Pref.DownloadSource=="自动"?"OVHcloud":Pref.DownloadSource;
  queueCustom=Pref.DownloadUrl;
  queueStop=stop;
  queueTotal=targets.Length;
  queueBudget=quick?0:checked(budget*SpeedBudget.MiB);
  delayDone=confirmTotal=confirmDone=downloadDone=downloadTotal=successfulDownloads=manualParallel=0;
  queueDone=queueFailed=queuePartial=queueBytes=0;
  queueCancelled=false;queueSmart=smart;queueQuick=quick;
  quicActive=0;delayCapacity=queueLimit=ParallelLimit;queuePer=perMiB;
  queueInterrupted=userCancelled=false;insufficient=0;
  lock(queueResults){queueStarted=Now;queueEnded=default;queueResults.Clear();}
  queueStages.Clear();
  foreach(var line in targets)queueStages[line.Id]="排队中";
  void Finish(Line line,string error,bool downloaded=false){
   lock(queueResults){
    line.Bench.Error=error;
    var r=line.Bench;
   bool partial=error!=""&&(r.Passed>0||r.AlternateMs>0||downloaded);
   queueStages[line.Id]=partial?"部分成功":error!=""?"失败":downloaded&&r.LowConfidence?"样本不足":"完成";
   if(queueStages[line.Id]=="样本不足")insufficient++;
   queueResults[line.Id]=new{ms=r.Median,speed=downloaded?r.LastSpeed:null,low=downloaded&&r.LowConfidence,
    source=downloaded?r.SampleSource:"",error,at=Now};
   if(r.Passed>0||r.AlternateMs>0||downloaded)ObserveProbe(line,1);
   else if(r.DelayFailed)ObserveProbe(line,0);
   queueDone++;
   if(partial)queuePartial++;
   else if(error!="")queueFailed++;
   }
  }
  async Task Probe(Line line,string mode,int bytes){
   if(Dead||!CheckOnline())stop.Cancel();
   stop.Token.ThrowIfCancellationRequested();
   queueStages[line.Id]=mode=="standard"?"测延迟":mode=="first"?"测响应":"测下载";
   var test=Benchmark(line,mode,bytes,stop);
   try{changed();}
   catch{stop.Cancel();throw;}
   finally{await test;}
   stop.Token.ThrowIfCancellationRequested();
  }
  try{
   var retries=new List<(Line Line,int Remaining,string Error,string Note,int Origin)>();
   int reserved=0;
   async Task Measure(Line line,int remaining){
    int share=(queueBudget-queueBytes-reserved)/remaining;
    if(perMiB!=0)share=Math.Min(share,perMiB*SpeedBudget.MiB);
    bool downloaded=false;
    queueActive=line;
    string error=line.Bench.Error;
    foreach(var mode in smart?new[]{"download"}:new[]{"first","download"}){
     if(line.Excluded||!Lines.Contains(line)){error="线路不可用，已跳过剩余项目";break;}
     await Probe(line,mode,share);
     if(line.Bench.RetryDownload&&mode=="download")break;
     if(mode=="download")downloaded=line.Bench.Error=="";
     if(line.Bench.Error!="")error+=(error==""?"":"；")+line.Bench.Error;
    }
    var r=line.Bench;
    if(r.RetryDownload&&smart&&!line.Excluded&&Lines.Contains(line)){
     int left=share-r.TotalBytes;
     reserved+=left;
     retries.Add((line,left,error,r.SampleNote,(Array.IndexOf(DownloadNames,r.SampleSource)+1)%AutomaticSources));
     queueStages[line.Id]="等待重试";
     return;
    }
    downloadDone++;
    if(downloaded&&!r.LowConfidence)successfulDownloads++;
    Finish(line,error,downloaded);
   }
   bool Recent(Line l)=>l.Bench.Epoch==networkEpoch&&l.Bench.Tun==TunOn&&l.Bench.Passed>=2&&
    BenchReading.Fresh(Now,l.Bench.StandardAt,BenchReading.DelayFreshness);
   var pending=new Queue<Line>(quick?targets:targets.OrderBy(l=>Recent(l)?l.Bench.Median??double.MaxValue:double.MaxValue).ToArray());
   // Existing per-line delay probes do not own BENCH. Pause new probes during each early download.
   bool early=!quick&&targets.Length>1;
   if(early)downloadTotal=targets.Length;
   // Keep the manual queue independent of background throttling after a download.
   var limit=queueLimit;
   var window=new ProbeBudget(limit);
   var running=new List<(Task Task,int Cost)>();
   var deferred=new Queue<Line>();
   int quic=0,missed=0,checkedCount=0;
   async Task VerifyBatchNetwork(){
    if(!TunOn&&!Pref.SmartDns.Enabled)return;
    stop.Token.ThrowIfCancellationRequested();
    try{await Shell.VerifyResolver(this,2).WaitAsync(stop.Token);}
    catch(ResolverCheckFailed){
     throw new InvalidDataException("多条线路同时失败，节点 DNS 实时复核异常。已暂停测速，可修复连接后继续未完成项");
    }
    if(TunOn&&!await DesktopPathReady(stop.Token))
     throw new InvalidDataException("应用经 TUN 访问测试网站失败。已暂停测速，请检查连接后继续");
   }
   async Task Dispatch(Line line){
    bool hy2=line.Type=="hysteria2";
    if(hy2)Interlocked.Increment(ref quicActive);
    try{await Delay(line);}
    finally{Interlocked.Decrement(ref manualParallel);if(hy2)Interlocked.Decrement(ref quicActive);}
   }
   async Task Delay(Line line){
    await Probe(line,"standard",0);
    var r=line.Bench;
    Interlocked.Increment(ref delayDone);
    lock(window)window.Observe(r.Passed>=2&&r.Passed==r.Attempts&&r.Median<1500,limit);
    if(r.Attempts==0&&r.Error!="")Finish(line,r.Error);
    else if(r.Passed==0){Interlocked.Increment(ref missed);queueStages[line.Id]="等待复核";}
    else if(quick)Finish(line,r.Error);
    else queueStages[line.Id]="等待下载";
   }
   try{
    while(pending.Count>0||deferred.Count>0||running.Count>0||early&&targets.Any(l=>queueStages[l.Id]=="等待下载")){
     stop.Token.ThrowIfCancellationRequested();
     // Timeouts on a few offline routes should not reduce an entire subscription to two slots.
     delayCapacity=Math.Max(Math.Min(4,limit),window.Limit(limit));
     if(early){
      var candidate=targets.Where(l=>queueStages[l.Id]=="等待下载")
       .OrderByDescending(l=>l.Bench.Passed==l.Bench.Attempts).ThenBy(l=>l.Bench.Median).FirstOrDefault();
      if(candidate!=null){
       await Measure(candidate,targets.Length-downloadDone-retries.Count);
       var r=candidate.Bench;
       early=r.RetryDownload||r.DownloadFailed||r.LowConfidence||r.LastSpeed is not >0;
       queueActive=null;
       changed();
       continue;
      }
     }
     while(!stop.IsCancellationRequested&&running.Count<delayCapacity){
      // Cap concurrent QUIC handshakes without blocking other protocols behind them.
      if(quic>=2){
       while(pending.TryPeek(out var head)&&head.Type=="hysteria2")deferred.Enqueue(pending.Dequeue());
      }
      var pool=quic<2&&deferred.Count>0?deferred:pending;
      if(!pool.TryDequeue(out var next))break;
      int cost=next.Type=="hysteria2"?1:0;
      quic+=cost;
      Interlocked.Increment(ref manualParallel);
      running.Add((Dispatch(next),cost));
     }
     stop.Token.ThrowIfCancellationRequested();
     var completed=await Task.WhenAny(running.Select(x=>x.Task));
     int index=running.FindIndex(x=>x.Task==completed);
     quic-=running[index].Cost;
     running.RemoveAt(index);
     await completed;
     if(delayDone>=12&&delayDone>=checkedCount+12&&missed*3>=delayDone*2){
      checkedCount=delayDone;
      await VerifyBatchNetwork();
     }
    }
   }finally{
    if(running.Count>0){
     stop.Cancel();
     // Draining probes must not replace the original DNS or TUN failure.
     try{await Task.WhenAll(running.Select(x=>x.Task));}
     catch(OperationCanceledException)when(stop.IsCancellationRequested){}
    }
   }
   // Recheck complete misses after competing requests have drained.
   var misses=targets.Where(l=>queueStages[l.Id]=="等待复核").OrderBy(l=>l.Type=="hysteria2").ToArray();
   confirmTotal=misses.Length;
   if(confirmTotal>=8&&checkedCount!=delayDone)await VerifyBatchNetwork();
   async Task Confirm(Line line){
    stop.Token.ThrowIfCancellationRequested();
    if(Dead||!CheckOnline())stop.Cancel();
    stop.Token.ThrowIfCancellationRequested();
    queueStages[line.Id]="复核延迟";
    changed();
    var r=line.Bench;
    if(line.Type=="hysteria2"){
     var rest=TimeSpan.FromSeconds(3)-(Now-r.StandardAt);
     if(rest>TimeSpan.Zero)await Task.Delay(rest>TimeSpan.FromSeconds(3)?TimeSpan.FromSeconds(3):rest,stop.Token);
    }
    var url=Strategy.TestUrl==""?TestUrl:Strategy.TestUrl;
    int ms=0,checks=0;
    // Screening saves requests on steady lines, never on a complete miss.
    do{
     var measured=await MeasureDelay(line,url,Math.Clamp(Pref.TimeoutSeconds,2,8),stop.Token,verifyStatus:true);
     stop.Token.ThrowIfCancellationRequested();
     if(measured==null){
      Interlocked.Increment(ref confirmDone);
      r.DelayFailed=false;
      Finish(line,"内核测速接口未返回有效结果，请检查内核运行状态");
      return;
     }
     ms=measured.Value;
     checks++;r.Attempts++;
    }while(ms<=0&&r.Attempts<4);
    r.StandardAt=Now;r.DelayFailed=ms<=0;
    r.Passed=ms>0?1:0;
    r.Median=ms>0?ms:null;
    r.Error=ms>0?$"复核有响应，仅成功 1/{r.Attempts} 次":"复核后仍无响应";
    RecordSpeedHistory(line,r.StandardAt,checks,r.Passed,r.Median,null);
    if(r.DelayFailed){
     var fallback=Strategy.AlternateUrl!=""?Strategy.AlternateUrl:Strategy.TestUrl==""?Alternate:"";
     if(Uri.TryCreate(url,UriKind.Absolute,out var primary)&&Uri.TryCreate(fallback,UriKind.Absolute,out var other)&&
        !string.Equals(primary.IdnHost.TrimEnd('.'),other.IdnHost.TrimEnd('.'),StringComparison.OrdinalIgnoreCase)){
      int alternate=await MeasureDelay(line,fallback,Math.Clamp(Pref.TimeoutSeconds,2,8),stop.Token,verifyStatus:true)??0;
      stop.Token.ThrowIfCancellationRequested();
      // Keep different targets out of the primary median and ranking.
      r.AlternateMs=alternate;
      r.Error=alternate>0?"主测试地址无响应，备用地址可达":"主、备用测试地址均未确认响应";
     }
    }
    Interlocked.Increment(ref confirmDone);
    if(quick||smart&&r.DelayFailed&&r.AlternateMs==0)Finish(line,r.Error);
    else queueStages[line.Id]="等待下载";
   }
   // Keep the next confirmation moving even when one VLESS route uses the full timeout.
   var review=new System.Collections.Concurrent.ConcurrentQueue<Line>(misses);
   async Task Review(){
    try{while(review.TryDequeue(out var line))await Confirm(line);}
    finally{Interlocked.Decrement(ref manualParallel);}
   }
   int workers=manualParallel=Math.Min(misses.Length,2);
   await Task.WhenAll(Enumerable.Range(0,workers).Select(_=>Review()));
   var downloads=targets.Where(l=>queueStages[l.Id]=="等待下载").OrderBy(l=>l.Bench.DelayFailed).ToArray();
   downloadTotal=downloadDone+retries.Count+downloads.Length;
   if(downloadTotal==0)return;
   int remaining=downloads.Length;
   foreach(var batch in downloads.Chunk(32)){
    stop.Token.ThrowIfCancellationRequested();
    foreach(var line in batch)await Measure(line,remaining--);
   }
   retrying=true;
   // Reclaim unused bytes for short partial reads before retrying.
   int spare=queueBudget-queueBytes-reserved;
   foreach(var item in retries){
    queueActive=item.Line;
    retryOrigin=item.Origin;
    string error=item.Error;
    bool ok=false;
    if(item.Line.Excluded||!Lines.Contains(item.Line))error="线路不可用，已跳过重试";
    else{
     int extra=Math.Min(spare,Math.Max(0,SpeedBudget.MiB-item.Remaining));
     spare-=extra;
     await Probe(item.Line,"download",item.Remaining+extra);
     var r=item.Line.Bench;
     ok=r.Error=="";
     r.SampleNote=item.Note+"；队尾重试"+(ok?"成功":"失败")+(r.SampleNote==""?"":"；"+r.SampleNote);
     if(!ok)error+=(error==""?"":"；")+r.Error;
    }
    downloadDone++;
    if(ok&&!item.Line.Bench.LowConfidence)successfulDownloads++;
    Finish(item.Line,error,ok);
   }
  }catch(OperationCanceledException)when(stop.IsCancellationRequested){queueCancelled=userCancelled;}
  finally{
   queueEnded=Now;queueInterrupted=!queueCancelled&&queueDone<queueTotal;
   foreach(var line in targets)
    if(queueStages[line.Id] is not ("完成" or "失败" or "部分成功" or "样本不足"))queueStages[line.Id]=queueCancelled?"已取消":"中断";
   manualParallel=quicActive=0;queueActive=null;retrying=false;retryOrigin=-1;
   queueStop=null;
   FlushHistory();
   changed();
  }
 }
 internal string SpeedQueueResult()=>queueInterrupted?$"测速中断 · 已处理 {queueDone}/{queueTotal} 条":queueCancelled?
  $"测速队列已取消 · 完成 {queueDone}/{queueTotal} 条，部分成功 {queuePartial} 条，失败 {queueFailed} 条":
  $"测速队列已完成 · {queueDone}/{queueTotal} 条，样本不足 {insufficient} 条，部分成功 {queuePartial} 条，失败 {queueFailed} 条";
}

partial class Shell {
 object SpeedState(int savedBudgetMiB)=>new{
  source=pref.DownloadSource,downloadUrl=pref.DownloadUrl,
  latencyColors=pref.DelayColors(),downloadColors=pref.DownloadColors,
  budgetMiB=SpeedBudget.Normalize(savedBudgetMiB),minMiB=SpeedBudget.MinMiB,maxMiB=SpeedBudget.MaxMiB,
  maxSelection=live?.Lines.Count??0,maxDownloadSelection=SpeedBudget.MaxDownloadSelection,queue=live?.SpeedState(),
  autoBudgetMiB=SpeedBudget.NormalizeAuto(pref.AutoBudgetMiB),autoCandidates=pref.AutoCandidates,
  autoUsedBytes=smoke?0:SpeedHistory.VisibleUsed(DateTime.UtcNow.Date),history=Array.Empty<SpeedHistory.LineRow>()
 };
 bool HandleSpeedCommand(string op,JsonElement message){
   if(op is not ("speedViewport" or "speedQueue" or "speedCancel" or "speedHistory" or "speedResults"))return false;
  if(!ready||quitting||smoke||!message.TryGetProperty("generation",out var gen)||
     gen.ValueKind!=JsonValueKind.Number||!gen.TryGetInt32(out int value)||value!=generation)return true;
  var engine=live;
  if(engine==null)return true;
   if(op=="speedResults"){
    view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(engine.LastResults(generation)));
   }else if(op=="speedHistory"){
    SendSpeedHistory(engine,message);
   }else if(op=="speedViewport"){
   engine.SetSpeedViewport(ReadSpeedIds(message,Engine.SpeedViewportLimit));
  }else if(op=="speedCancel"){
    scheduledStop?.Cancel();
    engine.CancelSpeedQueue();
    engine.CancelBenchmark();
   Render();
  }else if(!busy){
    bool smart=message.TryGetProperty("smart",out var mode)&&mode.ValueKind==JsonValueKind.True;
    bool quick=!smart&&message.TryGetProperty("quick",out var flag)&&flag.ValueKind==JsonValueKind.True;
    int once=message.TryGetProperty("onceMiB",out var limit)&&limit.ValueKind==JsonValueKind.Number&&limit.TryGetInt32(out var n)?n:0;
    bool baseline=message.TryGetProperty("baseline",out var fixedSource)&&fixedSource.ValueKind==JsonValueKind.True;
    int per=message.TryGetProperty("perMiB",out var valuePer)&&valuePer.TryGetInt32(out var unit)?unit:0;
    StartSpeedQueue(engine,ReadSpeedIds(message,engine.Lines.Count),smart,quick,once,baseline,per);
  }
  return true;
 }
 static string[] ReadSpeedIds(JsonElement message,int limit){
  if(!message.TryGetProperty("ids",out var ids)||ids.ValueKind!=JsonValueKind.Array||ids.GetArrayLength()>limit)
   return Array.Empty<string>();
  var values=new string[ids.GetArrayLength()];
  int i=0;
  foreach(var id in ids.EnumerateArray()){
   if(id.ValueKind!=JsonValueKind.String)return Array.Empty<string>();
   values[i++]=id.GetString();
  }
  return values;
 }
 async void StartSpeedQueue(Engine engine,string[] ids,bool smart,bool quick,int once,bool baseline,int per){
  long last=-1000;
  void Changed(){
   if(quitting||engine!=live)return;
   long now=Environment.TickCount64;
   if(engine.SpeedBusy&&now-last<120)return;
   last=now;Render();
  }
  try{
   await engine.RunSpeedQueue(ids,Changed,smart,quick,once,baseline,per);
   if(!quitting&&engine==live){Log(engine.SpeedQueueResult());Render();}
  }
  catch(Exception ex){
   if(!quitting&&engine==live){Log(Explain(ex));Render();}
  }
 }
}
