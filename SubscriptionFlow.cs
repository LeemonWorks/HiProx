partial class Shell {
 int SubscriptionProxyPort=>live is {Dead:false,Port:>0}?live.Port:0;

 static string DisplaySubscription(Source source)=>string.IsNullOrWhiteSpace(source.Remark)?source.Name:source.Remark;

 static List<Line> SubscriptionLines(Source source)=>Line.Build(new(){Sources={source}});

 static SubscriptionRequest ReadSubscriptionRequest(JsonElement message){
  if(!message.TryGetProperty("download",out var value))return new();
  var options=value.Deserialize<SubscriptionRequest>()??throw new InvalidDataException("订阅下载设置无效");
  return options.Validate();
 }

 void InheritSubscriptions(Pref next,IReadOnlyList<Source> before){
  var previous=Line.Build(new(){Sources=before.ToList()});
  var after=Line.Build(next);
  NodeIdentity.InheritSelections(next,previous);
  for(int i=0;i<before.Count&&i<next.Sources.Count;i++)
   if(before[i].Url==next.Sources[i].Url)
    SubscriptionIntegrity.InheritLabels(next,previous.Where(x=>x.SourceIndex==i),after.Where(x=>x.SourceIndex==i));
  InheritSubscriptionHistory(after.Concat(previous));
 }

 void InheritSubscriptionHistory(IEnumerable<Line> lines){
  if(smoke)return;
  var aliases=lines.Where(x=>x.LegacySignature!=null&&x.LegacySignature!=x.Signature).ToArray();
  if(aliases.Length==0)return;
  NodeIdentity.InheritJournal(journal,aliases);
  lock(monitorHistoryLock){
   if(monitorFlushed)return;
   MonitorLoad(MonitorHour(DateTimeOffset.UtcNow));
   foreach(var group in aliases.GroupBy(x=>x.Signature)){
    if(monitorHistory.ContainsKey(group.Key))continue;
    var history=group.Select(x=>monitorHistory.GetValueOrDefault(x.LegacySignature)).Where(x=>x!=null)
     .OrderByDescending(x=>x.Latest).FirstOrDefault();
    if(history==null)continue;
    monitorHistory[group.Key]=history with{Key=group.Key};
    monitorHistory.Remove(history.Key);
    if(monitorStatsKey==history.Key)monitorStatsKey=group.Key;
    monitorDirty=true;monitorCatalog=null;
   }
  }
 }

 async Task ApplySubscriptionUpdate(Pref next,string[] urls){
  try{
    live?.Remember(next);
    if(live!=null&&!live.Dead&&UnchangedRoutes(next,live.Lines)){
     CaptureSnapshot(pref,"订阅更新");
     Store.Save("settings.bin",next);
    foreach(var line in live.Lines)line.Source=next.Sources[line.SourceIndex].Name;
    pref=next;live.Pref=next;generation++;
   }else await Apply(next,false,true);
   if(quitting)return;
   foreach(var url in urls)updateErrors.Remove(url);
   Log("已更新 "+urls.Length+" 份订阅");
  }catch(Exception e){
   foreach(var url in urls)updateErrors[url]=Explain(e);
   throw new InvalidDataException("合并验证失败，保留原配置 · "+Explain(e),e);
  }
 }
}
