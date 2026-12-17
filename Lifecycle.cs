using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Media.Imaging;
partial class Shell{
 async Task Apply(Pref p,bool startup=false,bool updating=false,bool? tun=null,string editedId=null){
  Log("正在校验配置并测试候选线路，旧线路保持运行…");
  p=p.Copy();
  live?.Remember(p);
  if(p.Region!=pref.Region){p.Last="";p.Selections.Remove("MAIN");}
  if(p.Google!=pref.Google)p.Selections.Remove("GOOGLE");
  if(p.AI!=pref.AI)p.Selections.Remove("AI");
  bool wantTun=tun??live?.TunOn??false;
  if(wantTun&&(smoke||!elevated))throw new InvalidDataException("请以管理员身份运行后手动开启 TUN。");
  var newCore=new Engine(p,Log){PrepareTun=wantTun};
  if(!string.IsNullOrEmpty(editedId)){
   var before=live.Lines.Single(x=>x.Id==editedId);
   var after=newCore.Lines.Single(x=>x.Id==editedId);
   if(before.Signature!=after.Signature){
    foreach(var key in p.Selections.Keys.ToArray())
     if(p.Selections[key]==before.Signature)p.Selections[key]=after.Signature;
    if(p.Last==before.Signature)p.Last=after.Signature;
    if(p.ManualPrimary==before.Signature)p.ManualPrimary=after.Signature;
    if(p.Backup==before.Signature)p.Backup=after.Signature;
    if(p.Backup2==before.Signature)p.Backup2=after.Signature;
   }
   if(p.Favorites.Remove(Key(before)))p.Favorites.Add(Key(after));
  }
  AttachJournal(newCore);
  newCore.Sampled=(line,ms)=>{if(live==newCore)MonitorSample(line,ms);};starting=newCore;
  try{
    await newCore.Start(live);await newCore.Warm();
   if(quitting)return;
    var old=live;
    newCore.VerifyPortHandoff(old);
   bool owned=old!=null&&ProxyState.Own(old.Port);
   if((old is {Dead:false}||updating)&&newCore.Routes.Any(r=>r.Active==null||!r.Active.Q.Ready(DateTime.UtcNow)))
    throw new InvalidDataException("候选线路未通过验证，保留原配置");
   newCore.Remember(p);
   bool oldTun=old is {TunOn:true,Dead:false};
   bool saved=false;
   try{
    if(!startup&&!smoke&&pref.Sources.Count>0)CaptureSnapshot(pref,updating?"订阅更新":"配置变更");
    if(oldTun)await old.SetTun(false);
     if(wantTun)await newCore.SetTun(true);
     if(quitting)return;
     newCore.VerifyPortHandoff(old);
     Store.Save("settings.bin",p);saved=true;
     if(owned&&!smoke&&old.Port!=newCore.Port)ProxyState.Change(old.Port,newCore.Port);
     await newCore.CommitPortHandoff(old);
     if(quitting)return;
    }catch(Exception error){
     newCore.Dispose();
     if(quitting)return;
     Exception settingsRecovery=null;
     if(saved){
      try{Store.Save("settings.bin",pref);}
      catch(Exception recovery){settingsRecovery=recovery;}
     }
     if(oldTun&&!old.TunOn){
      try{await old.SetTun(true);}
      catch(Exception recovery){
       string detail=settingsRecovery==null?"":"；旧设置也未能写回 · "+Explain(settingsRecovery);
       throw new InvalidDataException("切换失败，旧 TUN 恢复失败 · "+Explain(recovery)+detail,error);
      }
     }
     if(settingsRecovery!=null)throw new InvalidDataException("切换失败，旧设置未能写回 · "+Explain(settingsRecovery),error);
     throw;
   }
   ResetMainExit();ResetSites();CancelHealth();pref=p;live=newCore;starting=null;
   newCore.SelectionChanged=()=>{
    if(newCore!=live||quitting)return;
    try{live.Remember(pref);Store.Save("settings.bin",pref);}
    catch(Exception ex){Log("保留线路失败 · "+Explain(ex));}
   };
   old?.Dispose();
   live.Tick();live.BeginChecks();
   generation++;lastPoll=default;failures=0;uRate=dRate="—";
   if(!smoke&&startup&&(Resume?.Proxy??pref.Connect)&&live.Routes.All(r=>r.Active!=null)&&!owned)ProxyState.Enable(live.Port);

   if(startup)Resume=null;
   Log(live.Routes[0].Active!=null?"内核已就绪  ·  127.0.0.1:"+live.Port:"暂未找到可用线路，正在继续检测");
  }finally{if(starting!=null){starting.Dispose();starting=null;}}
 }
 void Toggle(bool command=false){
  try{
   if((busy&&!command)||live==null||smoke){Log("请等待内核就绪");return;}
   if(ProxyState.Own(live.Port)){ProxyState.Restore();Log("已恢复原系统代理，测速继续运行");}
   else{
    if(live.Dead||live.Routes.Any(r=>r.Active==null||!r.Active.Q.Ready(DateTime.UtcNow)))throw new InvalidDataException("线路尚未通过检测，请等待或立即复测");
    ProxyState.Enable(live.Port);Log("系统代理已开启");
   }
   ResetMainExit();ResetSites();Render();
  }catch(Exception e){Log(Explain(e));}
 }
 DateTime nextTunCheck,nextPollWarning;
 void Pulse(){
  if(quitting)return;
  if(!smoke){SaveJournal();MonitorTick();DesktopTick();}
  if(!smoke&&!busy&&pref.Auto&&DateTime.UtcNow>=refresh)Work(()=>UpdateSources(false),true);
  var e=live;
  if(e==null){Render();if(pref.Sources.Count>0&&!busy&&DateTime.UtcNow>=nextStart){nextStart=DateTime.UtcNow.AddMinutes(1);Work(()=>Apply(pref,true),true);}return;}
  if(e.Dead||failures>=4){
   if(!busy&&DateTime.UtcNow>=nextStart){
    if(DateTime.UtcNow>=resetAt){restarts=0;resetAt=DateTime.UtcNow.AddMinutes(5);}
    nextStart=DateTime.UtcNow.AddSeconds(12);
    if(++restarts<=3){
     Log("内核无响应，尝试恢复");
     Work(async()=>{try{await Apply(pref.Copy());}catch{if(e.Dead&&!smoke)ProxyState.Restore();throw;}},true);
    }else{if(e.Dead&&!smoke)ProxyState.Restore();Log("连续恢复失败，已暂停重试");nextStart=resetAt;}
   }
   Render();return;
  }
  if(e.TunOn&&!busy&&DateTime.UtcNow>=nextTunCheck){
   nextTunCheck=DateTime.UtcNow.AddSeconds(10);
   try{if(e.AdapterMissing()){Log("TUN 网卡已失效，正在重新验证");failures=4;return;}}
   catch(System.Net.NetworkInformation.NetworkInformationException){Log("无法确认 TUN 网卡状态");}
  }
  e.Tick();BenchmarkTick(e);SitePulse();HealthPulse();if(!reading&&(backgroundPowerDelay==null||failures>0||DateTime.UtcNow-lastPoll>=TimeSpan.FromSeconds(5)))Poll(e);
  Render();
 }
 double rateDown,rateUp;
 string uRate="—",dRate="—";
 static string Format(double bytes)=>bytes>=1048576?(bytes/1048576).ToString("0.0")+" MB/s":(bytes/1024).ToString("0.0")+" KB/s";
 async void Poll(Engine e){
  reading=true;
  try{
   int epoch=monitorEpoch;
   bool details=monitorDetails&&!monitorPaused&&backgroundPowerDelay==null;
   var snapshot=await e.Traffic(details);if(e!=live||quitting)return;
   if(details)MonitorRead(e,epoch,snapshot);
   failures=0;
   var now=DateTime.UtcNow;
   if(lastPoll!=default){
    double seconds=Math.Max(.1,(now-lastPoll).TotalSeconds);
    double u=Math.Max(0,e.Up-up0)/seconds,d=Math.Max(0,e.Down-down0)/seconds;
    e.ObserveTraffic(u+d);rateDown=d;rateUp=u;uRate=Format(u);dRate=Format(d);
   }
   up0=e.Up;down0=e.Down;lastPoll=now;
  }catch(Exception ex){
   if(live!=e||quitting)return;
   monitorError="流量快照不可用，显示上次数据";
   if(failures==0&&DateTime.UtcNow>=nextPollWarning){
    nextPollWarning=DateTime.UtcNow.AddMinutes(1);Log("读取内核状态失败 · "+Shell.ErrorHint(ex));
   }
   // A slow snapshot alone does not justify terminating active sessions.
   try{
    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(2));
    using var reply=await e.Api.GetAsync("version",timeout.Token);
    if(live==e)failures=0;
   }catch(Exception fault) when(fault is HttpRequestException or OperationCanceledException or ObjectDisposedException or IOException){
    if(live==e&&!quitting)failures++;
   }
  }
  finally{reading=false;}
 }
 readonly Dictionary<string,string> updateErrors=new();
 // Reordering a subscription does not change the live core's line IDs.
 internal static bool UnchangedRoutes(Pref next,List<Line> current){
  static IEnumerable<(int,string,string,bool)> Keys(IEnumerable<Line> lines)=>lines
   .Select(x=>(x.SourceIndex,x.Name,x.Signature,x.Filtered)).OrderBy(x=>x.SourceIndex)
   .ThenBy(x=>x.Name,StringComparer.Ordinal).ThenBy(x=>x.Signature,StringComparer.Ordinal).ThenBy(x=>x.Filtered);
  return Keys(Line.Build(next)).SequenceEqual(Keys(current));
 }
 async Task UpdateSources(bool force,int? only=null){
  if(only!=null&&(only<0||only>=pref.Sources.Count||pref.Sources[only.Value].Url==""))throw new InvalidDataException("请选择远程订阅");
  if(only==null)refresh=DateTime.UtcNow.AddMinutes(5);
  int updated=0,failed=0;
  var p=pref.Copy();
  var changed=new List<string>();
  for(int i=0;i<pref.Sources.Count;i++){
   if(only!=null&&only!=i)continue;
   var sub=pref.Sources[i];
   if(sub.Url==""||!force&&(sub.Hours==0||DateTime.UtcNow-sub.Updated<TimeSpan.FromHours(sub.Hours)))continue;
   try{
    var raw=await Store.Fetch(sub.Url,sub.Name);
    var issues=new List<string>();
    var s=await Task.Run(()=>Normalize(raw,issues));
    if(issues.Count>0)Log(sub.Name+" · 更新时跳过 "+issues.Count+" 项，"+issues.First());
    if(Line.Build(new(){Sources={s}}).Count==0)throw new InvalidDataException("无有效节点");
    p.Sources[i]=s with{Remark=sub.Remark,Hours=sub.Hours};
    changed.Add(sub.Url);
   }catch(Exception e){updateErrors[sub.Url]=Explain(e);Log(sub.Name+" 更新失败，保留缓存 · "+Explain(e));failed++;}
  }
  if(changed.Count>0&&!quitting){
   try{
    live?.Remember(p);
    if(live!=null&&!live.Dead&&UnchangedRoutes(p,live.Lines)){
     Store.Save("settings.bin",p);pref=p;live.Pref=p;
    }else await Apply(p,false,true);
    foreach(var url in changed)updateErrors.Remove(url);
    updated=changed.Count;
   }catch(Exception e){
    foreach(var url in changed)updateErrors[url]=Explain(e);
    failed+=changed.Count;Log("合并验证失败，保留原配置 · "+Explain(e));
   }
  }
  if(force||updated+failed>0)Log("订阅更新 "+updated+" 份，失败 "+failed+" 份");
 }
}
