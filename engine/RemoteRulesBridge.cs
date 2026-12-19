partial class Shell{
 DateTime nextRulePoll;
 readonly Dictionary<Guid,DateTime> retryRule=new();
 void PollRemoteRules(){
  var now=DateTime.UtcNow;
  if(smoke||busy||quitting||now<nextRulePoll)return;
  nextRulePoll=now.AddMinutes(2);
  var due=pref.RemoteRuleSets.FirstOrDefault(s=>s.Enabled&&s.Updated<=DateTimeOffset.UtcNow.AddDays(-1)&&retryRule.GetValueOrDefault(s.Id)<=now);
  if(due==null)return;
  retryRule[due.Id]=now.AddHours(1);
  Work(()=>ChangeRemoteRules(JsonSerializer.SerializeToElement(new{command="update",id=due.Id}),pref.Copy()),true);
 }
 object RemoteRuleState()=>pref.RemoteRuleSets.Select(set=>new{
  id=set.Id,name=set.Name,enabled=set.Enabled,action=set.Action,count=set.Rules.Length,updated=set.Updated
 }).ToArray();

 async Task ChangeRemoteRules(JsonElement message,Pref candidate){
  string command=message.GetProperty("command").GetString();
  try{
   candidate.RemoteRuleSets=await RemoteRules.ChangeAsync(pref.RemoteRuleSets,message);
  }catch(InvalidDataException ex) when(command=="update"){
   throw new InvalidDataException(ex.Message+" · 已保留上次有效缓存");
  }catch(Exception ex) when(ex is HttpRequestException or OperationCanceledException or IOException){
   throw new InvalidDataException(command=="update"?"无法下载规则集，已保留上次有效缓存":"无法下载远程规则集");
  }
   if(quitting)return;
  if(candidate.Sources.Count>0&&!candidate.Global&&!Engine.BuildRules(candidate).SequenceEqual(Engine.BuildRules(pref))){
   await Apply(candidate);
  }else{
   CaptureSnapshot(pref,"远程规则集");
   live?.Remember(candidate);
   Store.Save("settings.bin",candidate);
   pref=candidate;
    if(live!=null)live.Pref=candidate;
   }
   if(command=="remove"&&Guid.TryParse(message.GetProperty("id").GetString(),out var removed))retryRule.Remove(removed);
  if(!quitting)Log(command=="update"?"远程规则集已更新":"远程规则集已保存");
 }

 object RulePreviewReply(JsonElement message){
  var rows=UserRule.Read(message);
  var host=message.GetProperty("host").GetString();
  var process=message.TryGetProperty("process",out var field)?field.GetString():null;
  var draft=new Pref{Rules=rows,RemoteRuleSets=pref.RemoteRuleSets,Google=pref.Google,AI=pref.AI};
  var preview=UserRule.Preview(draft,host,process);
  var current=pref.DirectMode?("直连模式 · 自定义规则暂停",""):pref.Global?("全局模式 · 自定义规则暂停",""):
   live==null||live.Dead?("暂无运行中的内核",""):UserRule.Preview(live.Pref,host,process);
  return new{kind="rulePreview",id=message.GetProperty("id").GetInt32(),
   result=preview.Result,current=current.Item1,conflict=preview.Conflict,currentConflict=current.Item2,
   warnings=UserRule.Warnings(rows,draft.RemoteRuleSets),rows};
 }
}
