static class SpeedBudget {
 internal const int MiB=1024*1024,DefaultMiB=8,MinMiB=1,MaxMiB=32,MaxSelection=32;
 internal static int Normalize(int value)=>Math.Clamp(value,MinMiB,MaxMiB);
 internal static int Bytes(int value)=>Normalize(value)*MiB;
 internal static int Share(int value,int count)=>Bytes(value)/count;
 internal static int NormalizeAuto(int value)=>value>0?Math.Min(value,102400):100;
 internal static long AutoBytes(int value)=>(long)NormalizeAuto(value)*MiB;
 internal static int AutoAllowance(int value,long used)=>(int)Math.Clamp(AutoBytes(value)-used,0,Engine.SpeedBytes);
}

partial class Engine {
 CancellationTokenSource queueStop;
 int queueTotal,queueDone,queueFailed,queueBytes;
 Line queueActive;
 bool queueCancelled,queueSmart;
 internal void CancelSpeedQueue()=>queueStop?.Cancel();

 internal object SpeedState()=>new{
  total=queueTotal,done=queueDone,failed=queueFailed,
  bytes=queueBytes+(measuringDownload?queueActive?.Bench.Bytes??0:0),active=queueActive?.Id,
   running=queueStop!=null,cancelling=queueStop?.IsCancellationRequested==true,cancelled=queueCancelled,smart=queueSmart,
  parallel=Scanning?BatchLimit:background.Limit(BackgroundLimit)
 };

 internal async Task RunSpeedQueue(IReadOnlyList<string> ids,Action changed,bool smart=false){
  if(SpeedBusy||Dead||!CheckOnline())throw new InvalidDataException("测速通道正忙或节点不可用");
  Line[] targets;
  if(smart&&ids==null)targets=SpeedCandidates(Lines);
  else{
   if(ids==null||ids.Count is <1 or >SpeedBudget.MaxSelection)throw new InvalidDataException("请选择 1–32 条线路");
   var selected=ids.ToHashSet(StringComparer.Ordinal);
   var eligible=Lines.Where(l=>!l.Excluded&&selected.Contains(l.Id)).ToDictionary(l=>l.Id,StringComparer.Ordinal);
   targets=ids.Distinct(StringComparer.Ordinal).Select(id=>id!=null?eligible.GetValueOrDefault(id):null).ToArray();
   if(targets.Any(l=>l==null))throw new InvalidDataException("所选线路已更新，请重新选择");
   if(smart)targets=SpeedCandidates(targets);
  }
  if(targets.Length==0)throw new InvalidDataException("没有已验证健康的候选线路，请先检测延迟或使用深度测速");
  int share=SpeedBudget.Share(SpeedBudgetMiB,targets.Length);
  using var stop=CancellationTokenSource.CreateLinkedTokenSource(checkStop.Token);
  queueStop=stop;
  queueTotal=targets.Length;
  queueDone=queueFailed=queueBytes=0;
  queueCancelled=false;queueSmart=smart;
  try{
   string[] modes=smart?new[]{"standard","download"}:new[]{"standard","first","download"};
   foreach(var line in targets){
    stop.Token.ThrowIfCancellationRequested();
    queueActive=line;
    string error="";
    foreach(var mode in modes){
     if(Dead||!CheckOnline())stop.Cancel();
     stop.Token.ThrowIfCancellationRequested();
     if(line.Excluded||!Lines.Contains(line)){error="线路不可用，已跳过剩余项目";break;}
     var test=Benchmark(line,mode,share,stop);
      try{changed();}
      catch{stop.Cancel();throw;}
      finally{await test;}
     stop.Token.ThrowIfCancellationRequested();
     if(line.Bench.Error!="")error+=(error==""?"":"；")+line.Bench.Error;
     if(smart&&mode=="standard"&&error!="")break;
    }
    stop.Token.ThrowIfCancellationRequested();
    line.Bench.Error=error;
    queueDone++;
    if(error!="")queueFailed++;
   }
  }catch(OperationCanceledException)when(stop.IsCancellationRequested){queueCancelled=true;}
  finally{
   queueActive=null;
   queueStop=null;
   changed();
  }
 }
 internal string SpeedQueueResult()=>queueCancelled?
  $"测速队列已取消 · 完成 {queueDone}/{queueTotal} 条，失败 {queueFailed} 条":
  $"测速队列已完成 · {queueDone}/{queueTotal} 条，失败 {queueFailed} 条";
}

partial class Shell {
 object SpeedState(int savedBudgetMiB)=>new{
  latencyColors=pref.DelayColors(),downloadColors=pref.DownloadColors,
  budgetMiB=SpeedBudget.Normalize(savedBudgetMiB),minMiB=SpeedBudget.MinMiB,maxMiB=SpeedBudget.MaxMiB,
  maxSelection=SpeedBudget.MaxSelection,queue=live?.SpeedState(),
  autoBudgetMiB=SpeedBudget.NormalizeAuto(pref.AutoBudgetMiB),autoCandidates=pref.AutoCandidates,
  autoUsedBytes=smoke?0:SpeedHistory.VisibleUsed(DateTime.UtcNow.Date),history=Array.Empty<SpeedHistory.LineRow>()
 };
 bool HandleSpeedCommand(string op,JsonElement message){
   if(op is not ("speedViewport" or "speedQueue" or "speedCancel" or "speedHistory"))return false;
  if(!ready||quitting||smoke||!message.TryGetProperty("generation",out var gen)||
     gen.ValueKind!=JsonValueKind.Number||!gen.TryGetInt32(out int value)||value!=generation)return true;
  var engine=live;
  if(engine==null)return true;
   if(op=="speedHistory"){
    SendSpeedHistory(engine,message);
   }else if(op=="speedViewport"){
   engine.SetSpeedViewport(ReadSpeedIds(message,Engine.SpeedViewportLimit));
  }else if(op=="speedCancel"){
    scheduledStop?.Cancel();
    engine.CancelBenchmark();
   Render();
  }else if(!busy){
    bool smart=message.TryGetProperty("smart",out var mode)&&mode.ValueKind==JsonValueKind.True;
    bool all=smart&&(!message.TryGetProperty("ids",out var ids)||ids.ValueKind==JsonValueKind.Array&&ids.GetArrayLength()==0);
    StartSpeedQueue(engine,all?null:ReadSpeedIds(message,SpeedBudget.MaxSelection),smart);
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
 async void StartSpeedQueue(Engine engine,string[] ids,bool smart){
  void Changed(){if(!quitting&&engine==live)Render();}
  try{
   await engine.RunSpeedQueue(ids,Changed,smart);
   if(!quitting&&engine==live){Log(engine.SpeedQueueResult());Render();}
  }
  catch(Exception ex){
   if(!quitting&&engine==live){Log(Explain(ex));Render();}
  }
 }
}
