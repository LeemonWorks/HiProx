partial class Shell {
 Engine exitCore;
 int exitRevision;
 CancellationTokenSource exitRequest;
 ProbeResult exitResult;
 DateTime exitChecked,exitDue;
 int exitCount;
 string exitPrevious="";
 bool ExitCurrent=>live is {Dead:false}&&exitCore==live&&exitRevision==live.Revision&&connectedNow;
 object MainExitState(){
  bool valid=ExitCurrent&&exitResult!=null;
  return new {period=pref.Ui.ExitPeriod,running=exitRequest!=null,ip=valid?exitResult.Ip:"",state=valid?exitResult.State:"",region=valid?exitResult.Region:"",
   age=valid?(int)Math.Max(0,(DateTime.UtcNow-exitChecked).TotalSeconds):-1,count=valid?exitCount:0};
 }
 void ResetMainExit(){
  exitRequest?.Cancel();exitCore=null;exitResult=null;exitCount=0;exitPrevious="";exitDue=default;
 }
 void ExitTick(){
  if(smoke||quitting)return;
  if(exitCore!=null&&!ExitCurrent)ResetMainExit();
  if(!busy&&pref.Ui.ExitPeriod>0&&DateTime.UtcNow>=exitDue)ProbeMainExit();
 }
 async void ProbeMainExit(){
  var core=live;
  if(smoke||quitting||exitRequest!=null||core==null||core.Dead||!connectedNow||core.Routes[0].Paused||core.Routes[0].Active==null)return;
  if(!ExitCurrent)ResetMainExit();
  exitCore=core;exitRevision=core.Revision;
  using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(9));
  exitRequest=stop;
  try{
   using var client=HealthClient(core.MainProbePort);
   var result=await Health.Read(client,"www.cloudflare.com",stop.Token);
   if(quitting||!ExitCurrent||exitRequest!=stop)return;
   var priorCheck=exitChecked;exitChecked=DateTime.UtcNow;
   if(exitChecked-priorCheck>TimeSpan.FromSeconds(pref.Ui.ExitPeriod+20)||result.Ip==""||pref.Ui.ExitPeriod==0||exitResult==null||exitResult.Ip!=result.Ip)exitCount=0;
   exitResult=result;
   if(result.Ip!=""){
    exitCount++;
    var changed=core.Routes[0].Active.Track.Observe(new(exitChecked,result.Ip,result.Region,"",""));
    journalDirty=true;
    if(changed&&exitPrevious=="")Log("该节点出口与上次记录不同，保持当前线路");
    if(exitPrevious!=""&&exitPrevious!=result.Ip)Log("主线路出口 IP 已变化，保持当前线路");
    exitPrevious=result.Ip;
   }
  }catch(Exception ex){
   if(!quitting&&ExitCurrent){exitResult=null;exitCount=0;Log("主线路出口检测失败 · "+Explain(ex));}
  }finally{
   exitRequest=null;
   if(ExitCurrent)exitDue=DateTime.UtcNow.AddSeconds(pref.Ui.ExitPeriod);
   if(!quitting)Render();
  }
 }
}
