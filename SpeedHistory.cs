partial class Pref {
 public int AutoBudgetMiB {get;set;}=100;
 public bool AutoCandidates {get;set;}=false;
}

static class SpeedHistory {
 const string HistoryFile="speed-history.bin",BudgetFile="speed-budget.bin";
 const int Days=30,MaxSignatures=1024;
 internal const int MaxHistoryLines=8;
 static readonly object ledgerLock=new(),historyLock=new();
 static readonly Lazy<Ledger> savedLedger=new(()=>Store.Load<Ledger>(BudgetFile));
 static readonly Lazy<Dictionary<string,List<DaySample>>> savedHistory=new(()=>Store.Load<Dictionary<string,List<DaySample>>>(HistoryFile));
 static Ledger ledger;
 static DateTime prunedDay;

 internal sealed record Ledger(DateTime Day,long Used){
  public Ledger():this(default,0){}
 }
 internal sealed class DaySample {
  public DateTime Day {get;set;}
  public long Attempts {get;set;}
  public long Passed {get;set;}
  public long DelayCount {get;set;}
  public double DelaySum {get;set;}
  public long SpeedCount {get;set;}
  public double SpeedSum {get;set;}

  internal void Add(int attempts,int passed,double? ms,double? speed){
   Attempts+=attempts;Passed+=passed;
   if(ms is double delay){DelayCount++;DelaySum+=delay;}
   if(speed is double rate){SpeedCount++;SpeedSum+=rate;}
  }
  internal Row Summary()=>new(FormattableString.Invariant($"{Day:yyyy-MM-dd}"),
   DelayCount==0?null:Math.Round(DelaySum/DelayCount,1),
   SpeedCount==0?null:Math.Round(SpeedSum/SpeedCount,3),
   Attempts==0?0:Math.Round(100d*Passed/Attempts,1));
 }
 internal sealed record Row(string day,double? ms,double? speed,double success);
 internal sealed record LineRow(string day,string id,double? ms,double? speed,double success);

 internal static bool StorageError(Exception error)=>error is IOException or UnauthorizedAccessException or
  CryptographicException or JsonException or InvalidDataException or System.Security.SecurityException;

 static Ledger CurrentLedger(){
  var current=ledger??=savedLedger.Value;
  if(current.Used<0)throw new InvalidDataException("自动测速预算记录无效");
  return current;
 }
 internal static long Used(DateTime day){
  lock(ledgerLock){
   var current=CurrentLedger();
   return current.Day==day?current.Used:0;
  }
 }
 internal static long VisibleUsed(DateTime day){
  try{return Used(day);}
  catch(Exception error)when(StorageError(error)){return 0;}
 }
 internal static int Reserve(DateTime day,int budgetMiB){
  lock(ledgerLock){
   var current=CurrentLedger();
   if(day<current.Day)return 0;
   long used=current.Day==day?current.Used:0;
   int bytes=SpeedBudget.AutoAllowance(budgetMiB,used);
   // Charge the cap before opening the transfer. An interrupted process cannot reclaim it.
   if(bytes>0)SaveLedger(new(day,used+bytes));
   return bytes;
  }
 }
 internal static void Settle(DateTime day,int reserved,int read){
  lock(ledgerLock){
   var current=CurrentLedger();
   if(current.Day==day&&read>=0&&read<reserved)SaveLedger(current with {Used=current.Used-(reserved-read)});
  }
 }
 static void SaveLedger(Ledger next){
  Store.Save(BudgetFile,next);
  ledger=next;
 }

 static int pendingWrites;
 internal static void Flush(){
  lock(historyLock){
   if(pendingWrites==0)return;
   Store.Save(HistoryFile,savedHistory.Value);
   pendingWrites=0;
  }
 }
 internal static void Record(string signature,DateTime now,int attempts,int passed,double? ms,double? speed,bool batch){
  if(string.IsNullOrEmpty(signature))return;
  lock(historyLock){
   var history=savedHistory.Value;
   var day=now.Date;
   if(day!=prunedDay){
    var oldest=day.AddDays(1-Days);
    foreach(var key in history.Keys.ToArray()){
     history[key].RemoveAll(value=>value.Day<oldest||value.Day>day);
     if(history[key].Count==0)history.Remove(key);
    }
    prunedDay=day;
   }
   if(!history.TryGetValue(signature,out var samples)){
    if(history.Count>=MaxSignatures)
     history.Remove(history.MinBy(entry=>entry.Value.Max(value=>value.Day)).Key);
    history[signature]=samples=new();
   }
   var sample=samples.Find(value=>value.Day==day);
   if(sample==null){sample=new(){Day=day};samples.Add(sample);}
   sample.Add(attempts,passed,ms,speed);
   if(++pendingWrites>=32||!batch)Flush();
  }
 }

 static Row[] Read(string signature,DateTime now,int limit){
  var day=now.Date;
  var oldest=day.AddDays(1-Days);
  lock(historyLock){
   if(string.IsNullOrEmpty(signature)||!savedHistory.Value.TryGetValue(signature,out var samples))
    return Array.Empty<Row>();
   return samples.Where(sample=>sample.Day<=day&&sample.Day>=oldest)
    .OrderByDescending(sample=>sample.Day).Take(limit).Select(sample=>sample.Summary()).ToArray();
  }
 }
 internal static Row[] Recent(string signature,DateTime now){
  try{return Read(signature,now,2);}
  catch(Exception error)when(StorageError(error)){return Array.Empty<Row>();}
 }
 internal static LineRow[] Details(IEnumerable<Line> lines,DateTime now)=>lines
  .SelectMany(line=>Read(line.Signature,now,Days)
   .Select(row=>new LineRow(row.day,line.Id,row.ms,row.speed,row.success)))
  .OrderByDescending(row=>row.day).ThenBy(row=>row.id,StringComparer.Ordinal).ToArray();
}

partial class Engine {
 bool speedHistoryError;
 void FlushHistory(){
  try{SpeedHistory.Flush();}
  catch(Exception error)when(SpeedHistory.StorageError(error)){
   Log("测速历史保存失败 · "+Shell.ErrorHint(error));
  }
 }
 void RecordSpeedHistory(Line line,DateTime now,int attempts,int passed,double? ms,double? speed){
  try{SpeedHistory.Record(line.Signature,now,attempts,passed,ms,speed,queueStop!=null);speedHistoryError=false;}
  catch(Exception error)when(SpeedHistory.StorageError(error)){
   if(!speedHistoryError)Log("测速历史保存失败 · "+Shell.ErrorHint(error));
   speedHistoryError=true;
  }
 }
}

partial class Shell {
 void SendSpeedHistory(Engine engine,JsonElement message){
  SpeedHistory.LineRow[] history=Array.Empty<SpeedHistory.LineRow>();
  string error=null;
  try{
   IEnumerable<Line> lines;
   if(message.TryGetProperty("ids",out _)){
    var ids=ReadSpeedIds(message,SpeedHistory.MaxHistoryLines).ToHashSet(StringComparer.Ordinal);
    lines=engine.Lines.Where(line=>ids.Contains(line.Id));
   }else{
    var main=engine.Routes[0].Active;
    lines=main==null?Array.Empty<Line>():new[]{main};
   }
   history=SpeedHistory.Details(lines,DateTime.UtcNow);
  }catch(Exception ex)when(SpeedHistory.StorageError(ex)){error="无法读取测速历史 · "+Explain(ex);}
  view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new{kind="speedHistory",generation,history,error}));
 }
}
