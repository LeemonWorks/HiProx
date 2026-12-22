using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Web.WebView2.Core;
using Forms=System.Windows.Forms;
using System.Reflection;

partial class Shell:Window{
 Pref pref;
 Engine live,starting;
 internal Restart Resume;
 bool safeStart=Environment.GetCommandLineArgs().Contains("--safe-mode");
 bool busy,quitting,reading,smoke,ready;
 int failures,restarts;
 DateTime nextStart,refresh=DateTime.UtcNow.AddMinutes(1),lastPoll,resetAt,connected;
 long up0,down0;
 readonly List<string> log=new();
 readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
 readonly Forms.NotifyIcon tray=new(){Text="HiProx",Icon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath)};
 readonly WebView2 view=new();
 const string Startup=@"Software\Microsoft\Windows\CurrentVersion\Run";
 bool boot;
 string notice="",udpKey="";
 int generation;
 int removalRequest;
 TaskCompletionSource<bool> removalAnswer;
 bool owned=>live!=null&&!smoke&&ProxyState.Own(live.Port);
 public Shell(bool check=false){
  smoke=check;Title="HiProx";
  var area=SystemParameters.WorkArea;
  MinWidth=Math.Min(905,area.Width);MinHeight=Math.Min(655,area.Height);
  Width=Math.Min(1150,area.Width);Height=Math.Min(855,area.Height);
  WindowStartupLocation=WindowStartupLocation.Manual;
  Left=area.Left+(area.Width-Width)/2;Top=area.Top+(area.Height-Height)/2;Content=view;
  if(!smoke)ProxyState.Restore();
  Directory.CreateDirectory(Store.Root);
  if(!smoke&&!File.Exists(Store.FileOf(".hiprox-data")))File.WriteAllText(Store.FileOf(".hiprox-data"),"HiProx 4");
  pref=smoke?new():File.Exists(Store.FileOf("settings.bin"))?Store.Load<Pref>("settings.bin"):new Pref{CheckUpdates=true};
  if(pref.Ui is {LayoutChosen:false,Layout:"sites mode health" or "sites mode health route"})pref.Ui.Layout="route sites mode health";
  if(pref.Ui is {Fast:300,Good:900,Slow:1800}){pref.Ui.Fast=150;pref.Ui.Good=250;pref.Ui.Slow=400;}
  LoadJournal();
  if(!smoke)try{book=Store.Load<ExitBook>("exits.bin");}catch(Exception ex){Log("无法读取出口历史 · "+Explain(ex));}
  using var k=Registry.CurrentUser.OpenSubKey(Startup);
  boot=k?.GetValue("HiProx")!=null;
  tray.ContextMenuStrip=new Forms.ContextMenuStrip();
  tray.ContextMenuStrip.Items.Add("打开 HiProx",null,(_,_)=>Open());
  tray.ContextMenuStrip.Items.Add("切换系统代理",null,(_,_)=>Toggle());
  tray.ContextMenuStrip.Items.Add("退出并恢复代理",null,(_,_)=>Quit());
  tray.DoubleClick+=(_,_)=>Open();
  tray.BalloonTipClicked+=(_,_)=>Open();
  Deactivated+=(_,_)=>{if(ready&&!quitting)view.CoreWebView2.PostWebMessageAsJson("{\"kind\":\"conceal\"}");};
   Closing+=(_,e)=>{
    if(quitting)return;
    e.Cancel=true;
    if(removalAnswer?.TrySetResult(false)==true)
     view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new{kind="cancelRemoval",id=removalRequest}));
    Hide();
   };
  IsVisibleChanged+=(_,_)=>SyncViewPower();StateChanged+=(_,_)=>SyncViewPower();
   InitDesktop();timer.Tick+=(_,_)=>{
    if(!safeStart&&Resume?.Tun==true&&live==null&&pref.Sources.Count>0&&!busy&&DateTime.UtcNow>=nextStart)
     Work(()=>Apply(pref,true,tun:true),true);
    if(!smoke&&pref.CheckUpdates&&!downloading&&readyRelease==null&&DateTime.UtcNow>=nextReleaseCheck)_=CheckRelease(true);
    Pulse();
   };
   Loaded+=async(_,_)=>{
    if(!smoke)_=ListenForUpgrade();
    try{
    var env=await CoreWebView2Environment.CreateAsync(null,Store.FileOf("browser"));
    await view.EnsureCoreWebView2Async(env);
    view.AllowExternalDrop=true;
    var web=view.CoreWebView2;
    web.Settings.AreDevToolsEnabled=false;web.Settings.AreDefaultContextMenusEnabled=false;
    web.Settings.IsPasswordAutosaveEnabled=false;web.Settings.IsGeneralAutofillEnabled=false;
    web.Settings.AreBrowserAcceleratorKeysEnabled=false;
    web.NewWindowRequested+=(_,a)=>a.Handled=true;
    bool initial=true;
    web.NavigationStarting+=(_,a)=>{if(!initial)a.Cancel=true;initial=false;};
    web.PermissionRequested+=(_,a)=>a.State=CoreWebView2PermissionState.Deny;
    web.WebMessageReceived+=(_,a)=>{
     if(a.Source!="about:blank"||quitting)return;
     var msg=JsonSerializer.Deserialize<JsonElement>(a.WebMessageAsJson);
     if(HandleSpeedCommand(msg.GetProperty("op").GetString(),msg))return;
     if(msg.GetProperty("op").GetString()=="monitorView"){
      monitorDetails=msg.TryGetProperty("active",out var active)&&active.ValueKind==JsonValueKind.True;
      MonitorTick();return;
     }
     if(msg.GetProperty("op").GetString()=="forgetImport"){pendingImport=null;return;}
     if(msg.GetProperty("op").GetString()=="error"){Log("界面错误 · "+msg.GetProperty("line"));return;}
     if(msg.GetProperty("op").GetString()=="removeAnswer"){
      if(ready&&removalAnswer!=null&&msg.TryGetProperty("id",out var id)&&id.ValueKind==JsonValueKind.Number&&id.TryGetInt32(out int request)&&request==removalRequest)
       removalAnswer.TrySetResult(msg.TryGetProperty("accepted",out var answer)&&answer.ValueKind==JsonValueKind.True);
      return;
     }
     if(msg.GetProperty("op").GetString()=="ready"){
      if(ready)return;
      ready=true;tray.Visible=!smoke;timer.Start();Render();SyncViewPower();
      #if QA_BUILD
      if(smoke)VisualTest();
      #else
      if(smoke)return;
      #endif
       else{
        _=ListenUpdates();
        if(SilentStart){Hide();ShowInTaskbar=true;Opacity=1;}
        SignalSetupReady();
       if(Resume!=null)Log("更新后已重新启动 HiProx");
       if(pref.CheckUpdates)_=CheckRelease(true);
       if(safeStart){Resume=null;Log("安全模式 · 已暂停自动连接，请在诊断页选择修复连接");}
       else if(pref.Sources.Count>0)Work(()=>Apply(pref,true,tun:Resume?.Tun));
      }
     }else if(ready&&msg.GetProperty("op").GetString()=="vaultRefresh"){
      // Render reads the snapshot list without starting a backup or restore operation.
      Render();
     }else if(ready&&msg.GetProperty("op").GetString()=="rulePreview"){
      int id=msg.GetProperty("id").GetInt32();
      try{
       web.PostWebMessageAsJson(JsonSerializer.Serialize(RulePreviewReply(msg)));
      }catch(Exception ex){web.PostWebMessageAsJson(JsonSerializer.Serialize(new{kind="rulePreview",id,error=Explain(ex)}));}
     }else if(ready)Work(()=>Handle(msg));
    };
    using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("view");
    view.NavigateToString(new StreamReader(stream).ReadToEnd());
    }catch(Exception ex){
     if(quitting)return;
     if(smoke){File.WriteAllText(Store.FileOf("ui.txt"),ex.ToString());Environment.ExitCode=1;}
      else if(SetupReady!=Guid.Empty)Environment.ExitCode=1;
      else RetryRequested=AppNotice.Show("界面无法启动","请安装或修复 Microsoft Edge WebView2 运行组件后重新打开 HiProx。",this,pref.Ui.Theme,true);
    Quit();
   }
  };
 }
 void Open(){Show();WindowState=WindowState.Normal;Activate();Render();}
 bool powerBusy;
 Task backgroundPowerDelay;
 Visibility? viewVisibilityBeforePower;
 #if !NET6_0
 bool viewMemoryLow,memoryTargetUnavailable;
 #endif
 async void SyncViewPower(){
  if(!ready||quitting)return;
  bool InBackground()=>!IsVisible||WindowState==WindowState.Minimized;
  bool background=InBackground();
  if(background==(backgroundPowerDelay!=null))return;
  // The delay also identifies this uninterrupted background interval.
  backgroundPowerDelay=background?Task.Delay(750):null;
  var web=view.CoreWebView2;
  if(!background){
   // Restore the control immediately, even if a suspend request is still pending.
   if(viewVisibilityBeforePower is Visibility previous)
    RunStep("还原控件可见性",()=>{
     view.SetCurrentValue(UIElement.VisibilityProperty,previous);
     viewVisibilityBeforePower=null;
    });
   #if !NET6_0
   SetMemoryLow(false);
   #endif
  }
  if(powerBusy)return;
  powerBusy=true;
  try{
   while(!quitting){
    var delay=backgroundPowerDelay;
    if(delay==null){
     ResumeView();
     RunStep("刷新界面",Render);
     return;
    }
    await delay;
    if(quitting)return;
    if(delay!=backgroundPowerDelay)continue;
    if(!InBackground())return;

    if(view.IsVisible){
     RunStep("隐藏控件",()=>{
      viewVisibilityBeforePower??=view.Visibility;
      view.SetCurrentValue(UIElement.VisibilityProperty,Visibility.Hidden);
     });
    }
    // Let WPF process visibility changes and any queued restore before suspending.
    await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
    if(quitting)return;
    if(delay!=backgroundPowerDelay)continue;
    if(!InBackground())return;
    #if !NET6_0
    SetMemoryLow(true);
    #endif
    try{
     if(!quitting&&delay==backgroundPowerDelay&&InBackground()&&!view.IsVisible&&!web.IsSuspended){
      bool suspended=await web.TrySuspendAsync();
      if(!quitting&&delay==backgroundPowerDelay&&!suspended)
       Log("界面节能切换失败 · 挂起 · TrySuspendAsync 返回 false");
     }
    }catch(Exception e)when(IsPowerError(e)||quitting&&e is OperationCanceledException){ReportPowerError("挂起",e);}

    if(quitting||delay==backgroundPowerDelay)return;
    // A restore followed by another minimize can happen while TrySuspendAsync is pending.
    // Undo any stale suspension before processing the new background interval.
    if(backgroundPowerDelay!=null)ResumeView();
   }
  }finally{powerBusy=false;}

  void ResumeView()=>RunStep("恢复运行",()=>{if(web.IsSuspended)web.Resume();});
  #if !NET6_0
  void SetMemoryLow(bool low){
   if(memoryTargetUnavailable||viewMemoryLow==low)return;
   RunStep(low?"降低内存目标":"恢复内存目标",()=>{
    try{web.MemoryUsageTargetLevel=low?CoreWebView2MemoryUsageTargetLevel.Low:CoreWebView2MemoryUsageTargetLevel.Normal;}
    catch(NotImplementedException){memoryTargetUnavailable=true;return;}
    viewMemoryLow=low;
   });
  }
  #endif
  void RunStep(string stage,Action action){
   if(quitting)return;
   try{action();}
   catch(Exception e)when(IsPowerError(e)){ReportPowerError(stage,e);}
  }
  static bool IsPowerError(Exception e)=>e is NotImplementedException or InvalidOperationException or System.Runtime.InteropServices.COMException;
  void ReportPowerError(string stage,Exception e){
   if(!quitting)Log("界面节能切换失败 · "+stage+" · "+Shell.ErrorHint(e));
  }
 }
 public bool RetryRequested{get;private set;}
 public void Quit(){
   if(quitting)return;quitting=true;dnsShutdown.Cancel();updateStop.Cancel();removalAnswer?.TrySetResult(false);ResetSites();CancelHealth();timer.Stop();StopDesktop();FlushMonitor();SaveJournal(true);tray.Visible=false;tray.Dispose();
  try{if(!smoke)ProxyState.Restore();}finally{starting?.Dispose();live?.Dispose();view.Dispose();Close();}
 }
 internal static string ErrorHint(Exception e)=>e switch{
  TimeoutException or TaskCanceledException=>"请求超时，请检查网络后重试",
  OperationCanceledException=>"操作已取消",
  HttpRequestException or System.Net.Sockets.SocketException=>"连接失败，请检查网络和目标地址",
  InvalidDataException or System.Text.Json.JsonException=>"收到的数据格式异常，请检查配置或重新加载",
  UnauthorizedAccessException=>"权限不足，请检查文件访问权限",
  IOException=>"读写失败，请检查文件占用和可用空间",
  NotImplementedException or NotSupportedException=>"当前组件不支持此操作，请检查组件版本",
  ObjectDisposedException or InvalidOperationException=>"当前状态已变化，请稍后重试",
  System.Runtime.InteropServices.COMException=>"系统组件未响应，请重启应用后重试",
  _=>"请稍后重试，若问题持续请反馈操作步骤"
 };
 static string Explain(Exception e)=>e is InvalidDataException or ResolverCheckFailed?e.Message:e switch{
  FileNotFoundException=>"未找到本地配置，请手动导入。",
  CryptographicException=>"请用保存订阅的 Windows 用户打开。",
  TaskCanceledException=>"连接超时，请稍后重试。",
  HttpRequestException=>"网络请求失败，检查订阅地址或网络。",
  UnauthorizedAccessException=>"目录不可写，请把程序移到个人可写文件夹。",
  IOException=>"读写失败，请检查文件是否被占用以及磁盘可用空间。",
  InvalidOperationException=>"当前状态无法执行此操作，请等待正在进行的任务结束后重试。",
  _=>"操作未完成，请稍后重试。若问题持续，请在反馈中附上操作步骤。"};
 void Log(string message){RecordEvent(message);notice=message;}
 void RecordEvent(string message){
  log.Insert(0,DateTime.Now.ToString("HH:mm:ss")+"    "+message);
  if(log.Count>160)log.RemoveAt(log.Count-1);
 }
 async void Work(Func<Task> action,bool silent=false){
  if(busy){if(!silent)Log("上一项操作仍在进行");return;}
  busy=true;Render();
  try{await action();}
  catch(Exception e){if(!quitting){Log(Explain(e));if(live==null)nextStart=DateTime.UtcNow.AddMinutes(1);}}
  finally{busy=false;Render();}
 }
 static string Key(Line line)=>"节点/"+line.Source+"/"+line.Name;
 static readonly string osLabel="Windows "+(OperatingSystem.IsWindowsVersionAtLeast(10,0,22000)?"11":OperatingSystem.IsWindowsVersionAtLeast(10)?"10":OperatingSystem.IsWindowsVersionAtLeast(6,3)?"8.1":OperatingSystem.IsWindowsVersionAtLeast(6,2)?"8":"7")+" · "+System.Runtime.InteropServices.RuntimeInformation.OSArchitecture;
 string serviceLabel;
 DateTime serviceRefresh;
 string NetworkServiceStatus(){
  if(DateTime.UtcNow>=serviceRefresh){
   serviceRefresh=DateTime.UtcNow.AddSeconds(5);
   try{serviceLabel=TunService.Status();}catch(UnauthorizedAccessException){serviceLabel="无查询权限";}
  }
  return serviceLabel;
 }
 void Render(){
  if(!ready||quitting||(!IsVisible||WindowState==WindowState.Minimized)&&!smoke)return;
  var now=DateTime.UtcNow;var e=live;var main=e?.Routes[0];bool on=connectedNow;
  if(on&&connected==default)connected=now;
  if(!on)connected=default;
  var backups=main?.Backups.Select(x=>x.Id).ToArray();
  string route(string key)=>e?.Routes.FirstOrDefault(r=>r.Key==key)?.Active?.Id;
  if(udpKey!=PathKey){udpReport=null;udpKey=PathKey;}
  var state=new{tunService=smoke?"预览":NetworkServiceStatus(),legacyBuild=Environment.Version.Major==6,updateVersion=availableVersion?.ToString(),releaseNotes=sentNotes==releaseNotes?null:releaseNotes,updateStatus,updateFailed,downloading,updateReady=readyRelease!=null,autoUpdates=pref.CheckUpdates,supportUrl=AuthorSupport.Url,runtime=new{os=osLabel,build=Environment.OSVersion.Version.Build,cpus=Environment.ProcessorCount,core=e?.CoreVersion,web=view.CoreWebView2.Environment.BrowserVersionString},
   remoteRuleSets=RemoteRuleState(),speed=SpeedState(pref.SpeedBudgetMiB),smartDns=DnsState(),diagnosis=diagnosis,speedBusy=e?.SpeedBusy==true,mainExit=MainExitState(),monitor=MonitorState(),vault=VaultState(),strategy=pref.Strategy,ui=pref.Ui,networkLabel,sceneMode=Scene,toolsResult,lineSession=e?.LineSession,generation,busy,notice,log,boot,on,system=owned,tun=e?.TunOn==true&&!e.Dead,elevated,global=pref.Global,direct=pref.DirectMode,pathKey=PathKey,udp=udpReport,health=HealthState(),websites=SiteState(),checking=e?.Checking??false,dead=e?.Dead??true,testing=e?.Pending??0,scanning=e?.Scanning??false,remaining=e?.Remaining??0,
   rateDown,rateUp,seconds=on?(int)(now-connected).TotalSeconds:0,port=e?.Port,count=e?.Count,up=uRate,down=dRate,
   active=main?.Active?.Id,backups,pinned=main?.Pinned?.Id,preferred=main?.PreferredBackup?.Id,secondary=main?.Secondary?.Id,missing1=main?.MissingFirst?.Length>0,missing2=main?.MissingSecond?.Length>0,paused=main?.Paused==true,changing=main?.Changing,
   failover=main?.FailoverSource is Line prior?new{from=prior.Id,at=main.FailoverAt.ToLocalTime().ToString("HH:mm"),rounds=main.FailoverRounds}:null,
   googleLine=route("GOOGLE"),aiLine=route("AI"),areas=Line.Areas.Keys.Append("其他"),
   webLine=route(e?.WebPolicy),apiLine=route(e?.ApiPolicy),
   rules=pref.Rules,settings=new{pref.Parallel,pref.TimeoutSeconds,pref.Compact,pref.LineView,pref.WarnUsage,pref.NotifyExit,pref.Auto,pref.Connect,pref.Interval,pref.Region,pref.Google,pref.AI,pref.Strict,pref.Keywords,pref.Exclude},
   sources=pref.Sources.Select(s=>new{name=s.Name,remark=s.Remark,usage=s.Usage,percent=s.RemainingPercent,expires=s.Expires?.ToUnixTimeSeconds(),error=updateErrors.GetValueOrDefault(s.Url),hours=s.Hours,remote=s.Url!="",time=s.Updated.ToLocalTime().ToString("yyyy-MM-dd HH:mm")}),
   lines=e?.Lines.Select(l=>new{id=l.Id,name=l.Name,region=l.Region,type=l.Type,source=l.Source,sourceIndex=l.SourceIndex,excluded=l.Excluded,duplicate=l.Duplicate,info=l.IsNotice,
    key=Key(l),alias=pref.NodeRemarks.GetValueOrDefault(Key(l)),favorite=pref.Favorites.Contains(Key(l)),ms=l.Q.DisplayMs,fail=l.Q.Failures,confirmed=l.Q.ConfirmedFailures,
    rank=e.QualityRank(l),bench=e.BenchState(l),success=l.Track.Attempts>0?(int?)Math.Round(100d*l.Track.Success/l.Track.Attempts):null,
    jitter=l.Track.Success>1?(int?)l.Track.Jitter:null,
    tcp=l.Bench.Tcp,first=l.Bench.First,speed=l.Bench.Epoch==e.NetworkEpochForSpeed&&l.Bench.Tun==e.TunOn?l.Bench.Speed:null,tcpSupported=!e.TunOn&&BenchReading.SupportsTcp(l),
    tcpAge=BenchReading.Age(now,l.Bench.TcpAt),firstAge=BenchReading.Age(now,l.Bench.FirstAt),speedAge=BenchReading.Age(now,l.Bench.SpeedAt),
    downloadState=l.Bench.DownloadState,bodyMs=l.Bench.BodyMs,downloadFirst=l.Bench.DownloadFirst,downloadBytes=l.Bench.TotalBytes,gap=l.Bench.LongestGap,
    speedTest=l.Bench.Running,speedError=l.Bench.Error,testing=l.Testing,
    ready=l.Q.Ready(now),age=BenchReading.Age(now,l.Q.DisplayAt),
    score=l.Track.Score,cooling=!l.Track.Recovered(now),history=l.Q.History})
  };
  view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(state));
  sentNotes=releaseNotes;
  notice="";
 }
 string RemovalImpact(int i){
  var used=new List<string>();
  if(live!=null){
   bool Uses(string key)=>live.Routes.FirstOrDefault(r=>r.Key==key)?.Active?.SourceIndex==i;
   if(Uses("MAIN"))used.Add("主线路");
   if(Uses(live.WebPolicy))used.Add("Claude 网页");
   if(Uses(live.ApiPolicy))used.Add("Claude API");
   if(Uses("GOOGLE"))used.Add("Google");
   if(live.Routes[0].Backups.Any(l=>l.SourceIndex==i)||live.Routes[0].PreferredBackup?.SourceIndex==i||live.Routes[0].Secondary?.SourceIndex==i)used.Add("备用线路");
  }
  return (used.Count>0?"正在使用此来源："+string.Join("、",used)+"。\n":"")+
   (pref.Sources.Count==1?"这是最后一份来源，将停止内核并恢复系统代理。":"将重新校验线路，连接可能中断，出口 IP 可能变化。")+
   (live?.TunOn==true?"\nTUN 会中断，期间可能直连。":"");
 }
  async Task Handle(JsonElement m){
   string op=m.GetProperty("op").GetString();
   if(smoke&&op is not ("notice" or "backup2" or "clearSecond" or "stability" or "favorite" or "nodeRemark" or "remark" or "rescan" or "pin" or "manual" or "backup" or "auto" or "clearBackup" or "filters" or "routing"))return;
   if(op is "subscriptionRequest" or "saveSubscriptionRequest" or "previewImport" or "vergePreview" or "commitImport" or "nodeShare" or "nodeCopy" or "nodeEdit" or "nodeDelete"){await ImportAction(m);return;}
   if(m.GetProperty("generation").GetInt32()!=generation)throw new InvalidDataException("配置已变化，请重新选择");
  if(op=="aboutLink"){OpenAboutLink(m.GetProperty("key").GetString());return;}
  if(op=="notice"){ReadNotice(m.GetProperty("key").GetString());return;}
  if(op is "supportOpen" or "supportCopy"){SupportAuthor(op);return;}
  if(op is "appUpdateManual" or "appUpdatePick" or "appUpdateInstall" or "legacyImport" or "removeApp" or "toggleUpdates"){await UpdateCommand(op,m);return;}
  if(SiteCommand(op,m)||await MonitorCommand(op,m)||await VaultCommand(op,m)||await StrategyCommand(op,m)||await DesktopCommand(op,m))return;
  string S(string key)=>m.GetProperty(key).GetString();
  bool B(string key)=>m.GetProperty(key).GetBoolean();
  if(op=="benchmark"){
   var selected=live?.Lines.FirstOrDefault(x=>x.Id==S("id"))??throw new InvalidDataException("线路已变化");
   StartBenchmark(live,selected,S("mode"));return;
  }
  if(op=="testSites"){
   if(live is not {Dead:false,SiteReady:true}||live.Routes[0].Active==null)throw new InvalidDataException("请先准备可用线路");
   StartSites(m.TryGetProperty("host",out _)?S("host"):null);return;
  }
  var p=pref.Copy();
  Line Node()=>live?.Lines.FirstOrDefault(x=>x.Id==S("id"))??throw new InvalidDataException("线路已更新");
  switch(op){
   case "quit":Quit();return;
   case "stability":case "lookupExit":await LineReport(Node(),op=="lookupExit",m.GetProperty("request").GetInt32());return;
   case "share":Share(m);return;
   case "power":Toggle(true);return;
   case "global":
    p.Global=B("enable");
    p.DirectMode=!p.Global&&m.TryGetProperty("direct",out var directMode)&&directMode.ValueKind==JsonValueKind.True;
    if(p.Global==pref.Global&&p.DirectMode==pref.DirectMode)return;
    if(p.Sources.Count>0){await Apply(p);return;}break;
   case "tunServiceInstall":case "tunServiceRemove":
    if(live?.TunOn==true)throw new InvalidDataException("请先关闭 TUN");
    await TunService.Manage(op=="tunServiceRemove");
    serviceRefresh=default;
    Log(op=="tunServiceRemove"?"网络服务已卸载":"网络服务已就绪");
    return;
   case "repairNetwork":
    if(p.Sources.Count==0)throw new InvalidDataException("请先添加订阅");
    if(live?.SpeedBusy==true)throw new InvalidDataException("请先停止测速再修复");
    p.SmartDns.Enabled=false;
    p.Strategy=p.Strategy with{Dns="",NodeDns=""};
    try{Engine.CheckLocalPort(p.Strategy.Port,live);}
    catch(InvalidDataException){p.Strategy=p.Strategy with{Port=0};Log("固定端口不可用，本次修复将自动分配端口");}
    await Apply(p,tun:false,repair:true);
    dnsStatus="已恢复默认解析";
    Log("已重新加载网络配置，请复测线路");
    return;
   case "tun":
    bool enable=B("enable");
    if(live==null||live.Dead)throw new InvalidDataException("请先准备可用线路");
    if(enable==live.TunOn)return;
    if(enable)await Apply(p,tun:true);
    else{
     try{await live.SetTun(false);CancelHealth();}
     catch(Exception err){
      live.Dispose();CancelHealth();
      if(!smoke)ProxyState.Restore();
      throw new InvalidDataException("无法确认 TUN 已关闭，已停止内核 · "+Explain(err));
     }
     try{await Apply(p,tun:false);Log("TUN 已关闭，已重新加载普通模式 DNS");}
     catch(Exception err){
      live.Dispose();CancelHealth();
      if(!smoke)ProxyState.Restore();
      throw new InvalidDataException("TUN 已关闭，普通模式重载失败，已停止旧内核 · "+Explain(err));
     }
    }
    return;
   case "udp":
    udpReport=null;Render();await CheckUdp(m);return;
   case "diagnose":
    if(live==null||live.Dead||ClaudeLine(live)==null)throw new InvalidDataException("请先准备可用线路");
    RunHealth(true);return;
   case "dns":await CheckDns();return;
   case "smartDns":await ConfigureDns(m);return;
   case "remoteRules":await ChangeRemoteRules(m,p);return;
   case "speedBudget":
    p.SetSpeedOptions(m);
    Store.Save("settings.bin",p);pref=p;
    if(live!=null){live.Pref=p;live.SpeedBudgetMiB=p.SpeedBudgetMiB;}Log("已保存测速预算");return;
   case "networkAudit":await NetworkAudit();return;
   case "clearHistory":
    var empty=new ExitBook();Store.Save("exits.bin",empty);book=empty;CancelHealth();ResetMainExit();foreach(var data in journal.Values)data.ResetExits();journalDirty=true;SaveJournal(true);Log("已清空出口历史");return;
   case "siteSettings":{
    int intervalSeconds=m.GetProperty("seconds").GetInt32();
    if(intervalSeconds is not(0 or 15 or 30 or 60 or 120 or 300))throw new InvalidDataException("无效的网站检测间隔");
    var selection=m.GetProperty("hosts").Deserialize<string[]>()??Array.Empty<string>();
    p.SiteHosts=selection.Select(SiteProbe.Validate).Distinct().ToList();
    if(p.SiteHosts.Count>32)throw new InvalidDataException("最多 32 个网站");
    var pinnedSites=m.TryGetProperty("pins",out var pins)?pins.Deserialize<string[]>():pref.SitePins?.ToArray();
    p.SitePins=p.SiteHosts.Intersect(pinnedSites??Array.Empty<string>()).ToList();
    p.SiteHosts=p.SiteHosts.OrderByDescending(p.SitePins.Contains).ToList();
    p.Ui.WebTimeout=Math.Clamp(m.GetProperty("timeout").GetInt32(),2,30);
    p.SiteSeconds=intervalSeconds;CaptureSnapshot(pref,"siteSettings");
    live?.Remember(p);Store.Save("settings.bin",p);pref=p;if(live!=null)live.Pref=p;
    ResetSites();Log(p.SiteHosts.Count==0?"网站检测已关闭":"已保存网站检测设置");return;
   }
   case "mainExit":ProbeMainExit();return;
   case "mainPeriod":
    p.Ui.ExitPeriod=m.GetProperty("seconds").GetInt32();p.Ui.Validate();
    ResetMainExit();Log(p.Ui.ExitPeriod==0?"主线路出口已改为手动检测":"已启用主线路出口检测");break;
   case "monitor":
    int seconds=m.GetProperty("seconds").GetInt32();
    if(seconds is not(0 or 15 or 30 or 60 or 120))throw new InvalidDataException("无效的检测间隔");
    p.ReferenceCheck=B("reference");p.MonitorSeconds=seconds;live?.Remember(p);Store.Save("settings.bin",p);pref=p;if(live!=null)live.Pref=p;
    CancelHealth();Log(seconds==0?"自动检测已关闭":"已保存自动检测间隔");return;
    case "rescan":
    if(live!=null){
     var ids=m.TryGetProperty("ids",out var scope)?scope.Deserialize<HashSet<string>>()??new():null;
     int total=live.Rescan(ids);
     Log($"已安排 {total} 条线路检测，保持当前线路");
    }return;
   case "manual":case "pin":case "backup":case "backup2":
    var target=Node();await live.Manual(target,op is "backup" or "backup2",op=="backup2",pin:op=="pin");
    live.Remember(pref);Store.Save("settings.bin",pref);
    Log((op=="backup2"?"第二备用已保存 · ":op=="backup"?"首选备用已保存，地区规则优先 · ":op=="pin"?"主线路已固定 · ":"主线路已切换，沿用当前策略 · ")+target.Name);return;
    case "auto":live.ResumeAuto();live.Remember(pref);Store.Save("settings.bin",pref);Log("已解除主线路指定，备用设置保持不变");return;
    case "clearBackup":case "clearSecond":
     if(live==null||live.Routes[0].Changing)throw new InvalidDataException("请等待线路就绪");
     var route=live.Routes[0];
     if(op=="clearBackup"){route.PreferredBackup=null;route.MissingFirst="";}
     else{route.Secondary=null;route.MissingSecond="";}
     live.Remember(pref);Store.Save("settings.bin",pref);Log("已清除指定备用，当前线路保持不变");return;
    case "nodeRemark":
     var nodeKey=Key(Node());
     var alias=S("remark").Trim();
     if(alias.Length>40||alias.Any(char.IsControl))throw new InvalidDataException("线路备注最多 40 个字符且不能含控制字符");
     if(alias.Length==0)p.NodeRemarks.Remove(nodeKey);
     else p.NodeRemarks[nodeKey]=alias;
     break;
    case "favorite":
     string key=Key(Node());if(!p.Favorites.Remove(key))p.Favorites.Add(key);break;
    case "remark":
     if(!m.TryGetProperty("index",out var index)||index.ValueKind!=JsonValueKind.Number||
        !index.TryGetInt32(out int sourceIndex)||sourceIndex<0||sourceIndex>=p.Sources.Count)
      throw new InvalidDataException("订阅索引无效");
     if(!m.TryGetProperty("remark",out var remark)||remark.ValueKind!=JsonValueKind.String)
      throw new InvalidDataException("备注必须为字符串");
     var sourceRemark=remark.GetString().Trim();
     if(sourceRemark.Length>40||sourceRemark.Any(char.IsControl))throw new InvalidDataException("订阅备注最多 40 个字符且不能含控制字符");
     p.Sources[sourceIndex]=p.Sources[sourceIndex] with{Remark=sourceRemark};
     break;
    case "filters":
    p.Exclude=m.GetProperty("exclude").Deserialize<List<string>>();p.Keywords=S("keywords").Trim();
    if(p.Sources.Count>0){await Apply(p);return;}break;
   case "saveRules":{
    p.Rules=UserRule.Read(m);
    if(!p.Rules.SequenceEqual(pref.Rules)){
     if(p.Sources.Count>0&&!p.Global&&!p.DirectMode)await Apply(p);
     else{
      CaptureSnapshot(pref,"修改规则");
      live?.Remember(p);
      Store.Save("settings.bin",p);pref=p;if(live!=null)live.Pref=p;
     }
    }
    if(!quitting){
     Log(p.Global||p.DirectMode?"规则已保存，切回规则模式后生效":live==null?"规则已保存，添加订阅后生效":"自定义规则已应用");
     view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new{kind="rulesSaved",rows=pref.Rules}));
    }
    return;
   }
   case "routing":
    p.Google=S("google");p.Region=S("region");p.AI=S("ai");p.Strict=B("strict");
    if(p.Sources.Count>0){await Apply(p);return;}break;
   case "import":
     foreach(var raw in Store.Local()){
      var s=await Task.Run(()=>Normalize(raw,new()));
      int i=p.Sources.FindIndex(x=>s.Url!=""&&x.Url==s.Url||x.Name==s.Name&&x.Url=="");
      if(i<0)p.Sources.Add(s);else p.Sources[i]=s with{Name=p.Sources[i].Name,Remark=p.Sources[i].Remark,Usage=p.Sources[i].Usage};
     }
    await Apply(p);return;
   case "file":
    var d=new OpenFileDialog{Title="导入订阅或节点配置",Filter="节点配置|*.yaml;*.yml;*.json;*.txt;*.conf"};
    if(d.ShowDialog(this)!=true)return;
    if(new FileInfo(d.FileName).Length>8000000)throw new InvalidDataException("文件过大");
    string name=System.IO.Path.GetFileName(d.FileName);
    if(p.Sources.Any(s=>s.Name==name))throw new InvalidDataException("同名文件已导入");
    var local=new Source(name,"",File.ReadAllText(d.FileName),DateTime.UtcNow);
    p.Sources.Add(await Task.Run(()=>Normalize(local,new())));await Apply(p);return;
   case "add":
    string u=S("url").Trim();
    if(p.Sources.Any(x=>x.Url==u))throw new InvalidDataException("此订阅已添加");
    var download=await Store.Fetch(u,"",SubscriptionProxyPort);
    p.Sources.Add(await Task.Run(()=>Normalize(download,new())));await Apply(p);return;
   case "updateOne":await UpdateSources(true,m.GetProperty("index").GetInt32());return;
   case "update":await UpdateSources(true);return;
   case "compact":p.Compact=B("enabled");p.LineView=m.TryGetProperty("view",out var layout51)&&layout51.GetString() is "list" or "cards" or "dense"?layout51.GetString():"";break;
   case "backupConfig":{
    var dlg=new SaveFileDialog{Title="导出当前 Windows 账户专用备份",FileName="HiProx-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".hiprox",Filter="HiProx 加密备份|*.hiprox",OverwritePrompt=true};
    if(dlg.ShowDialog(this)==true){
     live?.Remember(p);
     Store.SaveEncrypted(dlg.FileName,p);
     Log("已导出当前 Windows 账户专用的加密配置到 "+dlg.FileName);
    }
    return;
   }
    case "remove":{
     int idx=m.GetProperty("index").GetInt32();
     if(idx<0||idx>=p.Sources.Count)throw new InvalidDataException("订阅索引无效");
     var source=p.Sources[idx];
     string impact=RemovalImpact(idx);
     if(!IsVisible)return;
     removalAnswer=new(TaskCreationOptions.RunContinuationsAsynchronously);
     try{
      view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new{kind="removeConfirmation",id=++removalRequest,name=source.Remark==""?source.Name:source.Remark,impact}));
      if(!await removalAnswer.Task||quitting||!IsVisible)return;
     }finally{removalAnswer=null;}
     if(impact!=RemovalImpact(idx))throw new InvalidDataException("线路已变化，请重新确认移除");
    if(p.Sources.Count==1)CaptureSnapshot(pref,"移除订阅");p.Sources.RemoveAt(idx);
    if(p.Sources.Count>0){await Apply(p);return;}
     ResetSites();CancelHealth();ProxyState.Restore();live?.Dispose();live=null;p.Last=p.Backup=p.Backup2=p.ManualPrimary="";p.Selections.Clear();generation++;break;
    }
   case "settings":
    p.Parallel=m.GetProperty("parallel").GetInt32();
    p.TimeoutSeconds=m.GetProperty("timeout").GetInt32();
    if(p.Parallel is <2 or >24||p.TimeoutSeconds is <2 or >8)throw new InvalidDataException("检测参数无效");
    p.NotifyExit=B("notify");p.WarnUsage=B("warn");
    p.Auto=B("auto");p.Connect=B("connect");
    int interval=m.GetProperty("interval").GetInt32();
    if(interval is not(10 or 15 or 30 or 60))return;p.Interval=interval;
    CaptureSnapshot(pref,"settings");if(boot!=B("boot")){
     using var k=Registry.CurrentUser.CreateSubKey(Startup);
     if(!boot)k.SetValue("HiProx","\""+Environment.ProcessPath+"\" --tray");else k.DeleteValue("HiProx",false);
     boot=!boot;
    }break;
   default:return;
  }
  live?.Remember(p);
  Store.Save("settings.bin",p);pref=p;if(live!=null)live.Pref=p;
  if(op=="settings")view.CoreWebView2.PostWebMessageAsJson("{\"kind\":\"preferencesSaved\"}");
  if(op!="favorite")Log("已保存");
 }
}

