using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Media.Imaging;
partial class Shell{
 async Task Apply(Pref p,bool startup=false,bool updating=false,bool? tun=null,string editedId=null,bool verifyDns=false,bool repair=false){
  int dnsEpoch=networkGeneration;
  Log("正在校验配置并测试候选线路，旧线路保持运行…");
  p=p.Copy();
  live?.Remember(p);
  if(p.Region!=pref.Region){p.Last="";p.Selections.Remove("MAIN");}
  if(p.Google!=pref.Google)p.Selections.Remove("GOOGLE");
  if(p.AI!=pref.AI)p.Selections.Remove("AI");
  bool wantTun=tun??live?.TunOn??false;
  if(wantTun&&smoke)throw new InvalidDataException("界面预览不启用 TUN");
  if(wantTun&&!elevated&&Engine.OrderedRules(p).Any(x=>x.Rule.Type=="PROCESS-NAME"))
   throw new InvalidDataException("服务转发无法保留进程名规则。请以管理员身份开启原生 TUN，或停用进程规则后再试");
  if(wantTun&&!elevated&&!await Task.Run(TunService.Matches)){
   if(tun!=true||live?.TunOn==true)throw new InvalidDataException("请在诊断页修复网络服务");
   try{await TunService.Manage(false);}
   catch{if(startup)Resume=null;throw;}
   if(quitting)return;
  }
  if(!string.IsNullOrEmpty(editedId)){
   var before=live.Lines.Single(x=>x.Id==editedId);
   var editedLines=Line.Build(p);
   var after=editedLines.Single(x=>x.Id==editedId);
   if(before.Signature!=after.Signature){
    foreach(var key in p.Selections.Keys.ToArray())
     if(p.Selections[key]==before.Signature)p.Selections[key]=after.Signature;
    if(p.Last==before.Signature)p.Last=after.Signature;
    if(p.ManualPrimary==before.Signature)p.ManualPrimary=after.Signature;
    if(p.Backup==before.Signature)p.Backup=after.Signature;
    if(p.Backup2==before.Signature)p.Backup2=after.Signature;
   }
   // 名称、备注、收藏与节点排除随本次编辑迁移；与其他线路同名时保留原标签，避免串用。
   SubscriptionIntegrity.InheritLabel(p,before,after,editedLines);
  }
  Engine Candidate()=>new Engine(p,Log){
#if QA_BUILD
   NetworkAvailable=Environment.GetCommandLineArgs().Contains("--recovery-test")?()=>true:System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable,
#endif
   PrepareTun=wantTun,SpeedBudgetMiB=SpeedBudget.Normalize(p.SpeedBudgetMiB)};
  var newCore=starting=Candidate();
  bool recoveredDns=false;
  try{
    await newCore.Start(live);
   if(!verifyDns&&p.SmartDns.Enabled&&p.SmartDns.Picks.Length==3&&(startup||live==null||live.Dead||tun.HasValue)){
    try{await VerifyResolver(newCore,2);}
    catch(ResolverCheckFailed){
     var token=dnsShutdown.Token;
     if(!await p.SmartDns.RecoverNode(networkId,token,s=>newCore.MeasureResolver(2,s,wantTun||live?.TunOn==true,token))){
      Log("节点 DNS 未通过检测，未找到可用备用。可到诊断页修复连接");
     }else{
      if(quitting)return;
      Log("节点 DNS 无响应，正在验证备用解析器");
      newCore.Dispose();
      newCore=starting=Candidate();
      await newCore.Start(live);
      await VerifyResolver(newCore,2);
      recoveredDns=true;
     }
    }
   }
   if(quitting)return;
   PrepareJournal(newCore);
   newCore.Sampled=(line,ms)=>{if(live==newCore)MonitorSample(line,ms);};
   await newCore.Warm();
   if(tun.HasValue||verifyDns){
    var retry=newCore.Routes.Select(r=>r.Active).Where(l=>l!=null&&!l.Q.Ready(DateTime.UtcNow)).Distinct();
    await Task.WhenAll(retry.Select(l=>newCore.Probe(l)));
   }
   if(recoveredDns&&networkGeneration!=dnsEpoch)throw new InvalidDataException("网络已改变，未保存备用 DNS，请重新检测");
   if(recoveredDns&&newCore.Routes.Any(r=>r.Active==null||!r.Active.Q.Ready(DateTime.UtcNow)))
    throw new InvalidDataException("备用 DNS 已应答，但线路未通过复测，未保存更改。请在诊断页修复连接");
   if(verifyDns){
    await VerifyResolvers(newCore);
    if(dnsEpoch!=networkGeneration)
     throw new InvalidDataException("内核 DNS 复核失败，保留原配置");
   }
   if(quitting)return;
    var old=live;
    newCore.VerifyPortHandoff(old);
   bool owned=old!=null&&ProxyState.Own(old.Port);
   bool offlineRepair=repair&&!owned&&old?.TunOn!=true&&!wantTun;
   if(!offlineRepair&&(old is {Dead:false}||updating)&&newCore.Routes.Any(r=>r.Active==null||!r.Active.Q.Ready(DateTime.UtcNow)))
    throw new InvalidDataException("候选线路未通过验证，保留原配置");
   newCore.Remember(p);
   bool oldTun=old is {TunOn:true,Dead:false};
   bool saved=false,proxyChanged=false;
   try{
    if(!startup&&!smoke&&pref.Sources.Count>0)CaptureSnapshot(pref,updating?"订阅更新":"配置变更");
    if(oldTun)await old.SetTun(false);
     if(wantTun)await newCore.SetTun(true);
     if(quitting)return;
     newCore.VerifyPortHandoff(old);
     Store.Save("settings.bin",p);saved=true;
     if(owned&&!smoke&&old.Port!=newCore.Port){ProxyState.Change(old.Port,newCore.Port);proxyChanged=true;}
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
     if(proxyChanged){
      try{if(ProxyState.Own(newCore.Port))ProxyState.Change(newCore.Port,old.Port);}
      catch(Exception rollback){settingsRecovery=new InvalidDataException("系统代理端口未能恢复 · "+Explain(rollback),rollback);}
     }
     if(oldTun&&!old.TunOn){
      try{await old.SetTun(true);}
      catch(Exception recovery){
       string detail=settingsRecovery==null?"":"；回滚异常 · "+Explain(settingsRecovery);
       throw new InvalidDataException("切换失败，旧 TUN 恢复失败 · "+Explain(recovery)+detail,error);
      }
     }
     if(settingsRecovery!=null)throw new InvalidDataException("切换失败，回滚异常 · "+Explain(settingsRecovery),error);
     throw;
   }
   safeStart=false;
   ResetMainExit();ResetSites();CancelHealth();pref=p;live=newCore;starting=null;
   AttachJournal(newCore);
   DnsCoreStarted(verifyDns);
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
  PollRemoteRules();
  if(!smoke&&!busy&&!dnsRunning&&!netChanged&&live is {Dead:false,SpeedBusy:false} suspect&&suspect.CommonProbeFailure){
   suspect.ClearProbeFailures();
   Log("多条线路同时无响应，正在排查共同故障");
   Work(()=>CheckCommonFailure(suspect),true);
  }
  DnsTick();
  if(!smoke&&!safeStart&&!busy&&pref.Auto&&DateTime.UtcNow>=refresh)Work(()=>UpdateSources(false),true);
  var e=live;
  if(e==null){Render();if(!safeStart&&pref.Sources.Count>0&&!busy&&DateTime.UtcNow>=nextStart){nextStart=DateTime.UtcNow.AddMinutes(1);Work(()=>Apply(pref,true),true);}return;}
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
    CountTraffic(e.Down-down0,e.Up-up0);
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
    reply.EnsureSuccessStatusCode();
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
   if(!force&&pendingImport is { } open&&open.Until>DateTime.UtcNow&&open.Gen==generation)return;
   if(force)pendingImport=null;
   int failed=0,held=0;
   bool protectedDrop=false;
   var basis=pref.Sources.ToArray();
   var p=pref.Copy();
   var changed=new List<string>();
   var reports=new List<object>();
   for(int i=0;i<basis.Length&&!quitting;i++){
    if(only!=null&&only!=i)continue;
    var sub=basis[i];
    if(sub.Url==""||!force&&(sub.Hours==0||DateTime.UtcNow-sub.Updated<TimeSpan.FromHours(sub.Hours)))continue;
    var issues=new List<string>();
    try{
     var raw=await SubscriptionDownload.Fetch(sub,SubscriptionProxyPort);
     var s=await Task.Run(()=>Normalize(raw,issues));
     s=s with{Name=SubscriptionNames.Unique(s.Name,p.Sources.Where((_,j)=>j!=i))};
     var stats=SubscriptionIntegrity.Compare(SubscriptionLines(sub),SubscriptionLines(s),issues.Count,pref);
     reports.Add(new{index=i,name=DisplaySubscription(sub),nextName=DisplaySubscription(s),stats,issues});
     if(!force&&stats.Protected){
      const string reason="线路骤减、关键节点缺失或协议整体变更，缓存已保留；请手动更新并预览";
      updateErrors[sub.Url]=reason;Log(DisplaySubscription(sub)+" · "+reason);held++;continue;
     }
     protectedDrop|=stats.Protected;
     p.Sources[i]=s with{Integrity=stats};
     changed.Add(sub.Url);
    }catch(Exception e){
     string error=Explain(e);
     reports.Add(new{index=i,name=DisplaySubscription(sub),error,issues});
     updateErrors[sub.Url]=error;Log(DisplaySubscription(sub)+" 更新失败，保留缓存 · "+error);failed++;
    }
   }
   if(quitting)return;
   if(force){
    string token=changed.Count==0?null:Guid.NewGuid().ToString("N");
    string error="";
    if(token!=null){
     try{
      Line.Build(p); // Check combined limits before offering confirmation.
      pendingImport=new(token,generation,basis,p.Sources,DateTime.UtcNow.AddMinutes(10),null,protectedDrop,changed.ToArray());
     }catch(InvalidDataException e){token=null;error=e.Message;}
    }
    view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new{kind="intake",
     data=new{subscriptionPreview=true,token,protectedDrop,reports,failed,error}}));
    return;
   }
   if(changed.Count>0){
    InheritSubscriptions(p,basis);
    await ApplySubscriptionUpdate(p,changed.ToArray());
   }
   if(failed+held>0)Log($"订阅更新 {changed.Count} 份，失败 {failed} 份，保护 {held} 份");
  }
}
