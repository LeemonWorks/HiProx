using System.Net.Sockets;

enum MainExitKind { Baseline,Same,AddressChanged,FamilyChanged,RouteBaseline,Failed,Gap }
record MainExitSample(DateTime At,IPAddress Address,string State="",string Region=""){
 public string Ip=>Address?.ToString()??"";
 public string Family=>Address?.AddressFamily switch {
  AddressFamily.InterNetwork=>"IPv4",
  AddressFamily.InterNetworkV6=>"IPv6",
  _=>""
 };
}

partial class Shell {
 readonly record struct MainExitRoute(int Generation,string NodeId,DateTime SelectedAt);
 MainExitRoute? exitRoute;
 CancellationTokenSource exitRequest;
 MainExitSample exitSample,exitPrior;
 MainExitKind exitKind;
 DateTime exitDue;
 int exitReset;

 internal static IPAddress MainExitAddress(string ip){
  if(!IPAddress.TryParse(ip,out var address))return null;
  return address.IsIPv4MappedToIPv6?address.MapToIPv4():address;
 }
 static TimeSpan ExitWindow(int period)=>TimeSpan.FromSeconds(period==0?90:period+20);
 internal static MainExitKind ClassifyMainExit(MainExitSample prior,MainExitSample sample,bool routeChanged,bool reset,int period){
  if(sample.Address==null)return MainExitKind.Failed;
  if(routeChanged)return MainExitKind.RouteBaseline;
  if(reset)return MainExitKind.Gap;
  if(prior==null)return MainExitKind.Baseline;
  var gap=sample.At-prior.At;
  if(prior.Address==null||gap<TimeSpan.Zero||gap>ExitWindow(period))return MainExitKind.Gap;
  if(prior.Address.AddressFamily!=sample.Address.AddressFamily)return MainExitKind.FamilyChanged;
  return prior.Address.Equals(sample.Address)?MainExitKind.Same:MainExitKind.AddressChanged;
 }
 MainExitRoute? CurrentExitRoute(){
  var core=live;
  if(core is not {Dead:false}||!connectedNow)return null;
  var main=core.Routes[0];
  if(main.Paused||main.SelectorUncertain||main.Active==null)return null;
  // Use the main selector's timestamp; the engine revision also changes for split routes.
  return new MainExitRoute(generation,main.Active.Id,main.SelectedAt);
 }
 object MainExitState(){
  var route=CurrentExitRoute();
  var sample=route==exitRoute?exitSample:null;
  var prior=sample==null?null:exitPrior;
  int period=pref.Ui.ExitPeriod;
  var elapsed=sample==null?TimeSpan.Zero:DateTime.UtcNow-sample.At;
  return new {period,running=exitRequest!=null,ready=route!=null&&!live.Routes[0].Changing,
   node=sample==null?"":live.Routes[0].Active.Name,at=sample?.At,ip=sample?.Ip??"",family=sample?.Family??"",
   state=sample?.State??(exitRoute==null?"":"观测间断"),region=sample?.Region??"",age=sample==null?-1:(int)Math.Max(0,elapsed.TotalSeconds),
   previous=prior==null?null:new {at=prior.At,ip=prior.Ip,family=prior.Family,state=prior.State,region=prior.Region},
   kind=sample==null?(exitRoute==null?"":"Gap"):exitKind.ToString(),
   stale=sample!=null&&(elapsed<TimeSpan.Zero||elapsed>ExitWindow(period))};
 }
 void ResetMainExit(){
  exitReset++;exitRequest?.Cancel();exitSample=exitPrior=null;exitDue=default;
 }
 void ExitTick(){
  if(smoke||quitting)return;
  if(exitSample!=null&&CurrentExitRoute()!=exitRoute)ResetMainExit();
  if(!busy&&pref.Ui.ExitPeriod>0&&DateTime.UtcNow>=exitDue)ProbeMainExit();
 }
 async void ProbeMainExit(){
  if(smoke||quitting||exitRequest!=null)return;
  var route=CurrentExitRoute();
  if(route==null)return;
  var core=live;
  var main=core.Routes[0];
  if(main.Changing)return;
  var node=main.Active;
  if(exitSample!=null&&route!=exitRoute)ResetMainExit();
  int reset=exitReset;
   using var stop=CancellationTokenSource.CreateLinkedTokenSource(core.SiteLifetime);
   stop.CancelAfter(TimeSpan.FromSeconds(9));
  exitRequest=stop;
  try{
   const string host="www.cloudflare.com";
   ProbeResult result;
   try{
    using var client=HealthClient(core.MainProbePort);
    result=await Health.Read(client,host,stop.Token);
   }catch(Exception){
    result=new(host,"检测失败",0);
   }
   if(quitting||reset!=exitReset||CurrentExitRoute()!=route)return;
   if(main.Changing)result=new(host,"检测期间线路状态未确认",0);
   var sample=new MainExitSample(DateTime.UtcNow,MainExitAddress(result.Ip),result.State,result.Region);
   bool hadRoute=exitRoute!=null;
   exitKind=ClassifyMainExit(exitSample,sample,hadRoute&&route!=exitRoute,hadRoute&&exitSample==null,pref.Ui.ExitPeriod);
   exitPrior=exitSample;
   exitSample=sample;
   exitRoute=route;
   if(sample.Address!=null){
    var track=node.Track;
    var last=track.Exits.FirstOrDefault();
    // Match an equivalent legacy spelling without rewriting the saved observation.
    string ip=sample.Address.Equals(MainExitAddress(last?.Ip))?last.Ip:sample.Ip;
    track.Observe(new(sample.At,ip,sample.Region,"",""));
    journalDirty=true;
   }
   switch(exitKind){
    case MainExitKind.AddressChanged:RecordEvent("主线路同节点同地址族的出口 IP 已变化");break;
    case MainExitKind.FamilyChanged:RecordEvent("主线路出口地址族已切换");break;
    case MainExitKind.Failed:RecordEvent("主线路出口检测未能确认");break;
   }
  }finally{
   exitRequest=null;
   if(reset==exitReset&&CurrentExitRoute()==route)exitDue=DateTime.UtcNow.AddSeconds(pref.Ui.ExitPeriod);
   if(!quitting)Render();
  }
 }
}
