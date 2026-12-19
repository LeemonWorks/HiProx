using System.Globalization;
using System.Net.Http.Json;

partial class Shell {
 const string MonitorFile="monitor-quality.bin";
 const int MonitorLineLimit=3200;
 const int MonitorLabelLimit=120;
 const int MonitorFileLimit=48*1024*1024;
 static readonly int[] MonitorDays={1,7,30};
 static readonly int[] MonitorHours={1,6,24};
 static readonly int[] MonitorBins={24,28,30};

 sealed record MonitorConnection(string id,string host,string ip,string port,string process,string path,
  string network,string inbound,string line,string chain,string rule,string rulePayload,DateTimeOffset? start,
  long up,long down,double? upRate,double? downRate);

 // Connection data stays in memory, scoped to this controller instance.
 Engine monitorEngine;
 MonitorConnection[] monitorRows=Array.Empty<MonitorConnection>();
 DateTimeOffset? monitorAt;
 long monitorStamp,monitorUp,monitorDown;
 int monitorEpoch;
 bool monitorPaused,monitorDetails,monitorClosing,processPending,processEnabled;
 string monitorError="",monitorProcessError="";
 DateTimeOffset monitorProcessRetry;

 void MonitorAlignEngine(){
  var engine=live is {Dead:false,Api:not null}&&!smoke?live:null;
  if(engine==monitorEngine)return;
  monitorEngine=engine;
  monitorEpoch++;
  monitorRows=Array.Empty<MonitorConnection>();
  monitorAt=null;
  monitorUp=monitorDown=0;
  monitorError=monitorProcessError="";
  monitorProcessRetry=default;processEnabled=false;
 }

 void MonitorTick(){
  if(quitting||smoke)return;
  var now=DateTimeOffset.UtcNow;
  MonitorPersist(now);
  MonitorAlignEngine();
  bool wanted=monitorDetails&&!monitorPaused&&backgroundPowerDelay==null;
  if(!processPending&&monitorEngine!=null&&processEnabled!=wanted&&now>=monitorProcessRetry)
   SetProcessMode(monitorEngine,wanted);
 }

 bool MonitorCurrent(Engine engine,int epoch)=>
  !quitting&&!monitorPaused&&engine==monitorEngine&&engine==live&&!engine.Dead&&epoch==monitorEpoch;

 void MonitorRead(Engine engine,int epoch,JsonElement root){
  if(!monitorDetails||monitorClosing||backgroundPowerDelay!=null||!MonitorCurrent(engine,epoch))return;
  try{
   if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("connections",out var rows)||
      rows.ValueKind is not (JsonValueKind.Null or JsonValueKind.Array))
     throw new JsonException("Invalid core connections snapshot.");

   var now=DateTimeOffset.UtcNow;
   long stamp=Stopwatch.GetTimestamp();
   double elapsed=monitorAt.HasValue?(stamp-monitorStamp)/(double)Stopwatch.Frequency:0;
   var next=new Dictionary<string,MonitorConnection>(StringComparer.Ordinal);
   if(rows.ValueKind==JsonValueKind.Array&&rows.GetArrayLength()>0){
    var previous=monitorRows.ToDictionary(row=>row.id,StringComparer.Ordinal);
    var names=engine.Lines.ToDictionary(line=>line.Id,line=>line.Name,StringComparer.Ordinal);
    foreach(var item in rows.EnumerateArray()){
     string id=MonitorText(item,"id");
     if(!Guid.TryParseExact(id,"D",out _))continue;
     var row=MonitorParse(item,id,names);
     if(elapsed>0&&previous.TryGetValue(id,out var last)&&last.start==row.start){
      row=row with{
       upRate=row.up>=last.up?(row.up-last.up)/elapsed:null,
       downRate=row.down>=last.down?(row.down-last.down)/elapsed:null
      };
     }
     next[id]=row;
    }
   }
   monitorRows=next.Values.ToArray();
   monitorUp=MonitorBytes(root,"uploadTotal");
   monitorDown=MonitorBytes(root,"downloadTotal");
   monitorAt=now;
   monitorStamp=stamp;
   monitorError="";
  }catch(Exception e) when(e is HttpRequestException or OperationCanceledException or JsonException or ObjectDisposedException or IOException){
    if(MonitorCurrent(engine,epoch))monitorError="无法读取内核连接快照";
  }
 }

 async void SetProcessMode(Engine engine,bool enabled){
  processPending=true;
  try{
   using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(2));
   using var reply=await engine.Api.PatchAsJsonAsync("configs",new Map{["find-process-mode"]=enabled?"always":"strict"},stop.Token);
   reply.EnsureSuccessStatusCode();
   if(engine==monitorEngine){processEnabled=enabled;monitorProcessError="";monitorProcessRetry=default;}
  }catch(Exception e) when(e is HttpRequestException or OperationCanceledException or ObjectDisposedException or IOException){
   if(engine==monitorEngine){
    monitorProcessError="无法切换进程识别模式，请确认内核正在运行后重试。";
    monitorProcessRetry=DateTimeOffset.UtcNow.AddSeconds(20);
   }
  }finally{processPending=false;}
 }

 static string MonitorText(JsonElement item,string key){
  if(item.ValueKind!=JsonValueKind.Object||!item.TryGetProperty(key,out var value))return "";
  return value.ValueKind switch{JsonValueKind.String=>value.GetString()??"",JsonValueKind.Number=>value.GetRawText(),_=>""};
 }

 static long MonitorBytes(JsonElement item,string key)=>
  item.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.Number&&value.TryGetInt64(out var bytes)
   ?Math.Max(0,bytes):0;

 static MonitorConnection MonitorParse(JsonElement item,string id,Dictionary<string,string> names){
  item.TryGetProperty("metadata",out var metadata);
  string host=MonitorText(metadata,"host");
  if(host=="")host=MonitorText(metadata,"sniffHost");
  string path=MonitorText(metadata,"processPath"),process=MonitorText(metadata,"process");
  if(process==""&&path!="")process=path[(Math.Max(path.LastIndexOf('\\'),path.LastIndexOf('/'))+1)..];
  var chain=item.TryGetProperty("chains",out var hops)&&hops.ValueKind==JsonValueKind.Array
   ?hops.EnumerateArray().Where(hop=>hop.ValueKind==JsonValueKind.String)
     .Select(hop=>hop.GetString()).Where(name=>!string.IsNullOrEmpty(name)).ToArray()
   :Array.Empty<string>();
  string LineLabel(string name)=>names.GetValueOrDefault(name,name) switch{
   "DIRECT" or "Direct"=>"直连","REJECT" or "Reject"=>"拦截",var label=>label
  };
  string line=chain.FirstOrDefault(names.ContainsKey)??chain.FirstOrDefault()??"";
  DateTimeOffset? start=DateTimeOffset.TryParse(MonitorText(item,"start"),CultureInfo.InvariantCulture,
   DateTimeStyles.AssumeUniversal,out var when)?when:null;
  return new(id,host,MonitorText(metadata,"destinationIP"),MonitorText(metadata,"destinationPort"),process,path,
   MonitorText(metadata,"network"),MonitorText(metadata,"type"),LineLabel(line),
   string.Join(" / ",chain.Select(LineLabel)),MonitorText(item,"rule"),MonitorText(item,"rulePayload"),start,
   MonitorBytes(item,"upload"),MonitorBytes(item,"download"),null,null);
 }

 async Task<bool> MonitorCommand(string op,JsonElement m){
   if(op is not ("monitorPause" or "monitorClose" or "monitorRule" or "monitorStats" or "copyRuntimePort"))return false;
  if(!m.TryGetProperty("generation",out var revision)||revision.ValueKind!=JsonValueKind.Number||
     !revision.TryGetInt32(out int expected)||expected!=generation)
    throw new InvalidDataException("配置已变化，请重新选择");
   if(op=="copyRuntimePort"){
    if(live is not {Dead:false,Port:>0} current||!m.TryGetProperty("port",out var port)||
       port.ValueKind!=JsonValueKind.Number||!port.TryGetInt32(out int displayed)||displayed!=current.Port){
     notice="本地代理端口已变化，请重试";
     return true;
    }
    try{
     SubscriptionShare.Copy($"127.0.0.1:{current.Port}");
     notice="本地代理地址已复制";
    }catch(InvalidDataException e){notice=e.Message;}
    return true;
   }
   MonitorAlignEngine();
  if(op=="monitorPause"){
   if(!m.TryGetProperty("paused",out var paused)||paused.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
    throw new InvalidDataException("无效的暂停状态");
   if(monitorPaused!=paused.GetBoolean()){
    monitorPaused=paused.GetBoolean();
    monitorEpoch++;
    if(!monitorPaused){
     monitorAt=null;
     monitorError="";
     monitorRows=Array.Empty<MonitorConnection>();
    }
   }
   return true;
  }
  if(op=="monitorStats"){
   string key=MonitorText(m,"key");
   if(!m.TryGetProperty("days",out var days)||days.ValueKind!=JsonValueKind.Number||
      !days.TryGetInt32(out int range)||!MonitorDays.Contains(range)||
      key!=""&&!MonitorSignature(key))
    throw new InvalidDataException("无效的质量统计范围");
   monitorStatsRequest=m.GetProperty("request").GetInt32();
   monitorStatsKey=key;
   monitorStatsRange=Array.IndexOf(MonitorDays,range);
   return true;
  }

  if(!m.TryGetProperty("epoch",out var epoch)||epoch.ValueKind!=JsonValueKind.Number||
     !epoch.TryGetInt32(out int token)||monitorEngine==null||!MonitorCurrent(monitorEngine,token)||
     !MonitorFresh())
   throw new InvalidDataException("连接快照已过期，请刷新后重试");
  string id=MonitorText(m,"id");
  var row=monitorRows.FirstOrDefault(x=>x.id==id)??throw new InvalidDataException("该连接已结束或已刷新");
  if(op=="monitorClose"){
   if(!m.TryGetProperty("confirmed",out var confirmed)||confirmed.ValueKind!=JsonValueKind.True)
    throw new InvalidDataException("请先确认关闭该连接");
   if(monitorClosing)throw new InvalidDataException("正在关闭连接，请稍候");
   var engine=monitorEngine;
   // Discard any GET already in flight and defer new GETs until DELETE completes.
   monitorClosing=true;
   int closeEpoch=++monitorEpoch;
   try{
    using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(4));
    using var result=await engine.Api.DeleteAsync("connections/"+Uri.EscapeDataString(row.id),stop.Token);
    if(!MonitorCurrent(engine,closeEpoch))return true;
    bool gone=result.StatusCode==HttpStatusCode.NotFound;
     if(!result.IsSuccessStatusCode&&!gone)throw new InvalidDataException("内核未确认关闭连接 · HTTP "+(int)result.StatusCode);
    monitorRows=monitorRows.Where(x=>x.id!=id).ToArray();
    Log(gone?"该连接已结束":"已关闭单条连接");
   }finally{monitorClosing=false;}
   return true;
  }

  string type=MonitorText(m,"type");
  if(type is not ("DOMAIN" or "DOMAIN-SUFFIX" or "PROCESS-NAME"))throw new InvalidDataException("请选择域名规则类型");
  var rule=new UserRule(type,type=="PROCESS-NAME"?row.process:row.host,MonitorText(m,"action")).Normalize();
  var rows=pref.Rules;
   var comparison=type=="PROCESS-NAME"?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
   if(rows.Any(x=>x.Type==rule.Type&&string.Equals(x.Value,rule.Value,comparison)))
   throw new InvalidDataException("已有同目标规则，请在自定义规则页编辑");
  await Handle(JsonSerializer.SerializeToElement(new{
   op="saveRules",generation,rules=rows.Prepend(rule).ToArray()
  }));
  return true;
 }

 bool MonitorFresh()=>
  monitorAt.HasValue&&Stopwatch.GetTimestamp()-monitorStamp<=5L*Stopwatch.Frequency&&monitorError=="";

  // Only byte totals are retained for this process. Never record destinations here.
  readonly SortedDictionary<long,long[]> trafficBuckets=new();
  void CountTraffic(long down,long up){
   var now=DateTime.Now;
   var slot=new DateTimeOffset(now.Date.AddHours(now.Hour/3*3)).ToUnixTimeSeconds();
   while(trafficBuckets.Count>0&&trafficBuckets.First().Key<slot-31L*86400)trafficBuckets.Remove(trafficBuckets.First().Key);
   if(!trafficBuckets.TryGetValue(slot,out var counters))trafficBuckets[slot]=counters=new long[]{slot,0,0};
   counters[1]+=Math.Max(0,down);
   counters[2]+=Math.Max(0,up);
  }
  object MonitorState(){
   MonitorAlignEngine();
   var now=DateTimeOffset.UtcNow;
   string error=monitorError==""?"":"无法读取内核连接快照"+(monitorAt.HasValue?"，显示上次快照":"");
   return new{
    available=monitorEngine!=null,paused=monitorPaused,epoch=monitorEpoch,asOf=monitorAt,
    fresh=!monitorPaused&&MonitorFresh(),error,processWarning=monitorProcessError,
   traffic=trafficBuckets.Values,rows=monitorDetails?monitorRows:Array.Empty<MonitorConnection>(),upTotal=monitorUp,downTotal=monitorDown,stats=MonitorQuality(now)
  };
 }

 // Each probe contributes to three UTC resolutions. Keep 24 hourly, 28 six-hour and 30 daily
 // bins per configuration signature; the separate all-lines series also includes evicted lines.
 record struct MonitorBucket(int Total,int Ok,long Sum,int Min,int Max,int Last=0,long Variation=0,int[] Histogram=null){
  // Log-spaced buckets keep 30-day history bounded. Publish the upper percentile boundary.
  public static readonly int[] Bounds={20,40,60,80,100,125,150,180,220,260,300,360,450,550,700,900,1200,1500,1800,2200,3000,4500,6000,9000,12000,20000,60000};
  public MonitorBucket Add(int ms){
   if(Total==int.MaxValue)return this;
   if(ms<=0)return this with{Total=Total+1};
   int[] hist=Histogram==null?new int[Bounds.Length]:(int[])Histogram.Clone();
   int index=Array.FindIndex(Bounds,n=>ms<=n);
   if(index>=0)hist[index]++;
   return new(Total+1,Ok+1,Sum+ms,Ok==0?ms:Math.Min(Min,ms),Math.Max(Max,ms),ms,Variation+(Last>0?Math.Abs(ms-Last):0),hist);
  }
 }

 sealed record MonitorSeries(string Key,string Name,long Latest,Dictionary<long,MonitorBucket>[] Bins);
 readonly object monitorHistoryLock=new();
 readonly Dictionary<string,MonitorSeries> monitorHistory=new(StringComparer.Ordinal);
 object[] monitorCatalog;
 int monitorCatalogVersion;
 string monitorStatsKey="",monitorStoreError="";
 int monitorStatsRange,monitorStatsRequest;
 bool monitorLoaded,monitorDirty,monitorFlushed;
 DateTimeOffset monitorNextSave,monitorNextTrim;
 Task<string> monitorWriter;

 static bool MonitorSignature(string key)=>key.Length==64&&key.All(Uri.IsHexDigit);
 static long MonitorHour(DateTimeOffset now)=>now.ToUnixTimeSeconds()/3600;
 static long MonitorFirstBin(long hour,int range)=>hour/MonitorHours[range]-MonitorBins[range]+1;
 static MonitorSeries MonitorNewSeries(string key,string name,long hour)=>
  new(key,name,hour,MonitorDays.Select(_=>new Dictionary<long,MonitorBucket>()).ToArray());

 static bool MonitorValidBucket(MonitorBucket bucket)=>
  (bucket.Histogram==null||bucket.Histogram.Length==MonitorBucket.Bounds.Length)&&bucket.Total>0&&bucket.Ok>=0&&bucket.Ok<=bucket.Total&&
  (bucket.Ok==0?bucket.Sum==0&&bucket.Min==0&&bucket.Max==0:
   bucket.Min>0&&bucket.Max>=bucket.Min&&bucket.Sum>=(long)bucket.Min*bucket.Ok&&bucket.Sum<=(long)bucket.Max*bucket.Ok);

 void MonitorLoad(long hour){
  if(monitorLoaded)return;
  monitorLoaded=true;
  if(smoke)return;
  try{
   var file=new FileInfo(Store.FileOf(MonitorFile));
   if(!file.Exists)return;
   if(file.Length>MonitorFileLimit)throw new InvalidDataException();
   var saved=Store.Load<List<MonitorSeries>>(MonitorFile)??new();
   foreach(var series in saved.Take(MonitorLineLimit+1)){
    if(series?.Key==null||series.Name==null||series.Name.Length>MonitorLabelLimit||
       series.Key!=""&&!MonitorSignature(series.Key)||series.Latest<MonitorFirstBin(hour,2)*24||
       series.Latest>hour||series.Bins?.Length!=MonitorDays.Length||series.Bins.Any(bin=>bin==null))continue;
    monitorHistory.TryAdd(series.Key,series);
   }
   MonitorTrim(hour);
  }catch(Exception e) when(e is IOException or UnauthorizedAccessException or CryptographicException or JsonException or InvalidDataException){
   monitorStoreError="无法读取加密质量历史，本次统计从新样本开始";
  }
 }

 void MonitorTrim(long hour){
  foreach(var series in monitorHistory.Values){
   for(int range=0;range<MonitorDays.Length;range++){
    var bins=series.Bins[range];
    long first=MonitorFirstBin(hour,range),last=hour/MonitorHours[range];
    foreach(var key in bins.Where(pair=>pair.Key<first||pair.Key>last||!MonitorValidBucket(pair.Value)).Select(pair=>pair.Key).ToArray()){
     bins.Remove(key);
     monitorDirty=true;
    }
   }
  }
  foreach(var key in monitorHistory.Values.Where(series=>series.Bins[2].Count==0).Select(series=>series.Key).ToArray()){
   monitorHistory.Remove(key);
   monitorCatalog=null;
   monitorDirty=true;
  }
 }

 void MonitorSample(Line line,int ms){
  if(quitting||smoke||line?.Signature==null||!MonitorSignature(line.Signature))return;
  journalDirty=true;
  long hour=MonitorHour(DateTimeOffset.UtcNow);
  string name=line.Name??line.Signature;
  if(name.Length>MonitorLabelLimit)name=name[..MonitorLabelLimit];
  lock(monitorHistoryLock){
   if(monitorFlushed)return;
   MonitorLoad(hour);
   MonitorRecord("", "",hour,ms);
   MonitorRecord(line.Signature,name,hour,ms);
   monitorDirty=true;
  }
 }

 void MonitorRecord(string key,string name,long hour,int ms){
  if(!monitorHistory.TryGetValue(key,out var series)){
   if(key!=""&&monitorHistory.Count>=MonitorLineLimit+1){
    var oldest=monitorHistory.Values.Where(item=>item.Key!="").MinBy(item=>item.Latest);
    monitorHistory.Remove(oldest.Key);
   }
   monitorHistory[key]=series=MonitorNewSeries(key,name,hour);
   monitorCatalog=null;
  }else if(series.Latest!=hour||series.Name!=name){
   if(series.Name!=name)monitorCatalog=null;
   monitorHistory[key]=series with{Name=name,Latest=hour};
  }
  for(int range=0;range<MonitorDays.Length;range++){
   long bin=hour/MonitorHours[range];
   var bins=series.Bins[range];
   bins[bin]=bins.GetValueOrDefault(bin).Add(ms);
  }
 }

 object MonitorQuality(DateTimeOffset now){
  long hour=MonitorHour(now);
  lock(monitorHistoryLock){
   MonitorLoad(hour);
   if(monitorCatalog==null){
    monitorCatalogVersion++;
    monitorCatalog=monitorHistory.Values.Where(x=>x.Key!="")
     .OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(x=>x.Key,StringComparer.Ordinal)
     .Select(x=>(object)new{key=x.Key,name=x.Name}).ToArray();
   }
   int range=monitorStatsRange,hours=MonitorHours[range];
   var bins=monitorHistory.GetValueOrDefault(monitorStatsKey)?.Bins[range];
   long first=MonitorFirstBin(hour,range);
   var points=Enumerable.Range(0,MonitorBins[range]).Select(i=>{
    long slot=first+i;
    var sample=bins?.GetValueOrDefault(slot)??default;
    return new{
     time=slot*hours*3600,total=sample.Total,ok=sample.Ok,sum=sample.Sum,
     min=sample.Min,max=sample.Max
    };
   }).ToArray();
   var aggregate=new long[MonitorBucket.Bounds.Length];long pairs=0,variation=0;
    long last=hour/hours;
    if(bins!=null)foreach(var pair in bins.Where(x=>x.Key>=first&&x.Key<=last)){
    var sample=pair.Value;if(sample.Histogram==null)continue;
    for(int j=0;j<aggregate.Length;j++)aggregate[j]+=sample.Histogram[j];
    pairs+=Math.Max(0,sample.Ok-1);variation+=sample.Variation;
   }
   int? Quantile(double ratio){
    long total=aggregate.Sum();if(total==0)return null;
    long target=(long)Math.Ceiling(total*ratio);
    for(int j=0;j<aggregate.Length;j++)if((target-=aggregate[j])<=0)return MonitorBucket.Bounds[j];
    return null;
   }
   return new{request=monitorStatsRequest,p50=Quantile(.5),p95=Quantile(.95),jitter=pairs>0&&monitorStatsKey!=""?(double?)Math.Round(variation/(double)pairs):null,key=monitorStatsKey,days=MonitorDays[range],hours,points,lines=monitorCatalog,catalog=monitorCatalogVersion,error=monitorStoreError};
  }
 }

 List<MonitorSeries> MonitorSnapshot()=>monitorHistory.Values
  .Select(series=>series with{Bins=series.Bins.Select(bin=>new Dictionary<long,MonitorBucket>(bin)).ToArray()}).ToList();

 static string MonitorSave(List<MonitorSeries> snapshot){
  try{Store.Save(MonitorFile,snapshot);return "";}
  catch(Exception e) when(e is IOException or UnauthorizedAccessException or CryptographicException or JsonException){
   return "无法保存加密质量历史，请检查数据目录权限和可用空间。";
  }
 }

 void MonitorPersist(DateTimeOffset now){
  lock(monitorHistoryLock){
   if(monitorFlushed)return;
   long hour=MonitorHour(now);
   MonitorLoad(hour);
   if(now>=monitorNextTrim){
    MonitorTrim(hour);
    monitorNextTrim=now.AddMinutes(1);
   }
   if(monitorWriter?.IsCompleted==true){
    monitorStoreError=monitorWriter.GetAwaiter().GetResult();
    monitorDirty|=monitorStoreError!="";
    monitorWriter=null;
   }
   if(!monitorDirty||monitorWriter!=null||now<monitorNextSave)return;
   var snapshot=MonitorSnapshot();
   monitorDirty=false;
   monitorNextSave=now.AddMinutes(1);
   monitorWriter=Task.Run(()=>MonitorSave(snapshot));
  }
 }

 void FlushMonitor(){
  if(smoke)return;
  string error;
  lock(monitorHistoryLock){
   if(monitorFlushed)return;
   monitorFlushed=true;
   error=monitorWriter?.GetAwaiter().GetResult()??monitorStoreError;
     bool retry=monitorWriter!=null&&error!="";
   monitorWriter=null;
   if(monitorDirty||retry){
    MonitorTrim(MonitorHour(DateTimeOffset.UtcNow));
    error=MonitorSave(MonitorSnapshot());
    monitorDirty=false;
   }
   monitorStoreError=error;
  }
  if(error!="")Log(error);
 }
}
