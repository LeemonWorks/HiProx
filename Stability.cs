using System.Text.Json.Serialization;

sealed class DailyQuality {
 public DateTime Day {get;set;}
 public int N {get;set;}
 public int Good {get;set;}
 public long Sum {get;set;}
 public long Delta {get;set;}
 public int Pairs {get;set;}
 public int Sites {get;set;}
 public int Reached {get;set;}
 public int Observations {get;set;}
 internal DailyQuality Copy()=>(DailyQuality)MemberwiseClone();
}
record ExitObservation(DateTime At,string Ip,string Region,string Provider,string Asn);
sealed class StabilityRecord {
 public List<DailyQuality> Days {get;set;}=new();
 public List<ExitObservation> Exits {get;set;}=new();
 public List<DateTime> Changes {get;set;}=new();
 public DateTime LastSeen {get;set;}
 public DateTime LastFailure {get;set;}
 public int RecoveredCount {get;set;}
 [JsonIgnore] public int? Score {get;private set;}
 [JsonIgnore] public int Attempts {get;private set;}
 [JsonIgnore] public int Success {get;private set;}
 [JsonIgnore] public int Jitter {get;private set;}
 [JsonIgnore] public int Mean {get;private set;}
 [JsonIgnore] public int Services {get;private set;}
 [JsonIgnore] public int IpSamples {get;private set;}
 [JsonIgnore] public int SiteRate {get;private set;}
 [JsonIgnore] public DateTime Until;
 [JsonIgnore] public int Required;
 int previous;
 internal StabilityRecord Snapshot(){
  var copy=(StabilityRecord)MemberwiseClone();
  copy.Days=Days.Select(d=>d.Copy()).ToList();
  copy.Exits=new(Exits);copy.Changes=new(Changes);
  return copy;
 }
 DailyQuality Day(DateTime at){
   var day=Days.LastOrDefault(x=>x.Day==at.Date);
   if(day!=null)return day;
   day=new(){Day=at.Date};
   Days.Add(day);
   return day;
 }
 public void Refresh(DateTime at){
  Days.RemoveAll(x=>x.Day<at.Date.AddDays(-6)||x.Day>at.Date);
  Changes.RemoveAll(x=>x<at.AddDays(-7));
  Attempts=Days.Sum(x=>x.N);Success=Days.Sum(x=>x.Good);
  Services=Days.Sum(x=>x.Sites);IpSamples=Days.Sum(x=>x.Observations);
  SiteRate=Services==0?0:(int)Math.Round(100.0*Days.Sum(x=>x.Reached)/Services);
  int pairs=Days.Sum(x=>x.Pairs);
  Mean=(int)(Days.Sum(x=>x.Sum)/Math.Max(1,Success));
  Jitter=(int)(Days.Sum(x=>x.Delta)/Math.Max(1,pairs));
  if(Attempts<3){Score=null;return;}
  if(Success==0){Score=0;return;}
  double weighted=35.0*Success/Attempts,weights=35;
  if(Success>0){weighted+=10.0*200/(200+Mean);weights+=10;}
  if(pairs>0){weighted+=15.0*100/(100+Jitter);weights+=15;}
  if(Services>0){weighted+=.15*SiteRate;weights+=15;}
  if(IpSamples>1){weighted+=25.0/(1+Changes.Count);weights+=25;}
  Score=(int)Math.Round(100*weighted/weights);
 }
 public void Sample(int ms,DateTime now){
  var d=Day(now);d.N++;
  if(ms>0){
   d.Good++;d.Sum+=ms;
   if(previous>0){d.Delta+=Math.Abs(ms-previous);d.Pairs++;}
  }
  previous=ms;
  if(LastFailure!=default)RecoveredCount=ms>0?Math.Min(10,RecoveredCount+1):0;
  Refresh(now);
 }
 public void Service(bool ok,DateTime now){
  var d=Day(now);d.Sites++;if(ok)d.Reached++;Refresh(now);
 }
 public void ResetExits(){
  Changes.Clear();Exits.Clear();LastSeen=default;
  foreach(var d in Days)d.Observations=0;
  Refresh(DateTime.UtcNow);
 }
 public bool Observe(ExitObservation next){
  var prior=Exits.FirstOrDefault();
  bool changed=prior!=null&&prior.Ip!=next.Ip;
  if(changed)Changes.Add(next.At);
  if(prior==null||changed){
   Exits.Insert(0,next);
   if(Exits.Count>60)Exits.RemoveAt(60);
  }else if(next.Asn!="")Exits[0]=next with{At=prior.At};
  Day(next.At).Observations++;LastSeen=next.At;Refresh(next.At);
  return changed;
 }
 public void Configure(StrategySettings s){
  Required=s.RecoverySuccesses;
  Until=LastFailure==default?default:LastFailure.AddMinutes(s.CooldownMinutes);
 }
 public void Quarantine(DateTime now,StrategySettings s){
  LastFailure=now;RecoveredCount=0;Configure(s);
 }
 public bool Recovered(DateTime now)=>LastFailure==default||now>=Until&&RecoveredCount>=Required;
 public void Release(){LastFailure=Until=default;RecoveredCount=0;}
}
partial class Shell {
 Dictionary<string,StabilityRecord> journal=new();
 bool journalDirty,journalBlocked;
 DateTime journalDue,pruneAt;
 void LoadJournal(){
  if(smoke)return;
   try{
    var saved=Store.Load<Dictionary<string,StabilityRecord>>("stability.bin");
    if(saved==null||saved.Values.Any(x=>x?.Days==null||x.Exits==null||x.Changes==null||
       x.Days.Any(d=>d==null)||x.Exits.Any(e=>e==null)))
     throw new InvalidDataException("历史评分数据格式无效");
    journal=saved;
   }
  catch(Exception ex){journalBlocked=true;Log("历史评分读取失败，暂不覆盖原记录 · "+Explain(ex));}
 }
 void PrepareJournal(Engine e){
  if(smoke)return;
  foreach(var line in e.Lines){
   if(journal.TryGetValue(line.Signature,out var existing))line.Track=existing.Snapshot();
   line.Track.Configure(e.Strategy);line.Track.Refresh(DateTime.UtcNow);
  }
 }
 void AttachJournal(Engine e){
  if(smoke)return;
  InheritSubscriptionHistory(e.Lines);
  foreach(var l in e.Lines){
   if(!journal.TryGetValue(l.Signature,out var record))journal[l.Signature]=record=new();
   l.Track=record;record.Configure(e.Strategy);record.Refresh(DateTime.UtcNow);
  }
  journalDirty=true;
 }
 void SaveJournal(bool force=false){
  var now=DateTime.UtcNow;
  if(smoke||journalBlocked||!journalDirty&&!force||!force&&now<journalDue)return;
  journalDue=now.AddMinutes(2);
  try{
   if(now>=pruneAt){
    pruneAt=now.AddHours(1);
    var current=live?.Lines.Select(l=>l.Signature).ToHashSet()??new();
    foreach(var pair in journal.ToArray()){
     pair.Value.Refresh(now);
     if(!current.Contains(pair.Key)&&pair.Value.Days.Count==0&&pair.Value.LastSeen<now.AddDays(-7))journal.Remove(pair.Key);
    }
   }
   Store.Save("stability.bin",journal);journalDirty=false;
  }catch(Exception ex){Log("历史评分保存失败 · "+Explain(ex));}
 }
}
