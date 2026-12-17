using Microsoft.Web.WebView2.Core;
using System.Net.Sockets;
partial class Shell {
 sealed class PickerOwner(IntPtr handle):System.Windows.Forms.IWin32Window { public IntPtr Handle=>handle; }
 async void VisualTest(){
  using var result=new StreamWriter(Store.FileOf("ui.txt")){AutoFlush=true};
  try{
   var web=view.CoreWebView2;
   if(Environment.GetCommandLineArgs().Contains("--recovery-test")){
    timer.Stop();
    using var stop=new CancellationTokenSource();
    var listener=new TcpListener(IPAddress.Loopback,0);
    listener.Start();
    var serving=Smoke.Reply(listener,stop.Token);
    try{
     var cfg=new Pref{Auto=false,Connect=false,Strategy=new(){TestUrl="http://192.0.2.1/generate_204",AlternateUrl="http://192.0.2.2/generate_204"}};
     cfg.Sources.Add(new Source("QA","","proxies: [{name: QA-JP, type: http, server: 127.0.0.1, port: "+((IPEndPoint)listener.LocalEndpoint).Port+"}]",DateTime.UtcNow){Remark="保留备注测试"});
     await Apply(cfg);
     if(live.Dead||live.Routes[0].Active==null)throw new Exception("initial route");
     var crashed=live;
     crashed.Core.Kill();
     await crashed.Core.WaitForExitAsync();
     nextStart=default;Pulse();
     for(int i=0;busy&&i<300;i++)await Task.Delay(100);
     if(live==crashed||live.Dead||live.Routes[0].Active==null||Store.Load<Pref>("settings.bin").Sources.Single().Remark!="保留备注测试")throw new Exception("recovery failed "+string.Join(" ",log.Take(5)));
     result.WriteLine("core restart and remark persistence PASS");
     int epoch=networkGeneration;
     OnPower(null,new Microsoft.Win32.PowerModeChangedEventArgs(Microsoft.Win32.PowerModes.Resume));
     await Task.Delay(300);
     if(networkGeneration==epoch||dnsVerified||live.Dead)throw new Exception("resume state");
     result.WriteLine("resume event PASS");
    }finally{stop.Cancel();listener.Stop();await serving;}
    return;
   }
   if(Environment.GetCommandLineArgs().Contains("--power-test")){
    timer.Stop();
    async Task CheckView(string phase,bool suspended){
     await Task.Delay(1250);
     result.WriteLine($"{phase}: visible={view.IsVisible}, suspended={web.IsSuspended}");
     if(web.IsSuspended!=suspended||view.IsVisible==suspended||log.Any(l=>l.Contains("节能切换失败")))
      throw new Exception(phase);
     if(!suspended&&await web.ExecuteScriptAsync("document.readyState").WaitAsync(TimeSpan.FromSeconds(3))!="\"complete\"")
      throw new Exception("unresponsive "+phase);
    }
    WindowState=System.Windows.WindowState.Minimized;await CheckView("minimize",true);
    WindowState=System.Windows.WindowState.Normal;await CheckView("restore",false);
    Hide();await CheckView("tray",true);
    Show();await CheckView("show",false);
    for(int i=0;i<5;i++){Hide();await Task.Delay(90);Show();await Task.Delay(80);}
    await CheckView("rapid",false);
    Hide();await Task.Delay(120);
    result.WriteLine("PASS");
    return;
   }
   async Task Script(string s){if(await web.ExecuteScriptAsync("(()=>{"+s+";return true})()")!="true")throw new Exception("script "+s);}
   async Task Screen(string name){
    await Task.Delay(400);
    var body=await web.ExecuteScriptAsync("document.querySelector('main').innerText.length");
    if(!int.TryParse(body,out var count)||count<10)throw new Exception("blank "+name);
    using var output=File.Create(Store.FileOf(name+".png"));await web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,output);
    result.WriteLine(name+" "+count);
   }
   if(Environment.GetCommandLineArgs().Contains("--cards")){
    timer.Stop();
    Width=1140;Height=840;
    foreach(var pg in new[]{"home","subs","rules","connections","diagnostics","stats","settings","vault","events","tools"}){
     await Script("go('"+pg+"')");
     if(pg=="settings")await Script("searchPrefs('并发');if(prefTab!==2)throw Error('settings filter');searchPrefs('zzzz');if(prefEmpty.hidden)throw Error('settings empty');searchPrefs('');setPrefTab(0)");
     await Screen("z"+pg.Substring(0,Math.Min(pg.Length,7)));
     await Script("if(document.body.scrollWidth>innerWidth+1||document.body.getBoundingClientRect().bottom>document.querySelector('.dock').getBoundingClientRect().top+1)throw Error('dock or horizontal overflow')");
    }
    await Script("""
    d.dead=false;d.settings.Compact=false;d.ui.Theme='light'
    d.sources=[{name:'示例订阅'},{name:'备用网络 · 长名称测试订阅'},{name:'工作网络'}]
    d.areas=['新加坡','日本','美国']
    lines=d.lines=[210,42,108,0,340,116,64,90,0].map((ms,i)=>({
     id:'L'+i,name:['新加坡01-流媒体','东京 02 · 日常','洛杉矶 03','新加坡 04 · 一条很长的节点名称测试','大阪 05','西雅图 06','新加坡 07','东京 08','纽约 09'][i],
     sourceIndex:i%3,source:d.sources[i%3].name,region:d.areas[i%3],type:['anytls','vless','trojan'][i%3],ms,ready:!!ms,
     history:ms?[ms+28,ms+95,ms,ms+16,ms+49,ms+8,ms-2,ms]:[],score:ms?82+i:null,fail:i===8?3:0,age:0,favorite:i===1,speed:[2.34,0.78,6.25,null,0.21,12.34,3.4,null,null][i],speedAge:56+i,rank:ms?88-i:null,success:ms?100-i:null,jitter:ms?8+i:null,bench:{attempts:ms?3:0,passed:ms?3:0,median:ms||null,age:15+i,failed:i===8,lastSpeed:i===8?2.5:null,lastAge:i===8?630:56+i,history:[]}
    }))
    index=Object.fromEntries(lines.map(x=>[x.id,x]));d.active='L0';d.preferred='L1';d.secondary='L2';d.backups=['L1','L2']
    d.on=d.system=true;d.seconds=330;d.down='1.2 MB/s';d.up='32 KB/s'
    rates=[[2,1],[3,1],[6,2],[4,1],[2,1],[4,2],[7,1],[9,3],[6,2],[4,1]]
    go('home')
    """);
    await Screen("active");
    await Script("if(!document.querySelector('.rateTrend')||!document.body.innerText.includes(appVersion))throw Error('home metrics');if(document.querySelector('.route .node-readings').getBoundingClientRect().bottom>document.querySelector('.mainActions').getBoundingClientRect().top)throw Error('metrics overlap')");
    await Script("go('lines')");
    async Task Columns(int expected){
     var value=await web.ExecuteScriptAsync("(()=>{const items=[...document.querySelectorAll('.node-card')];return [innerWidth,items.filter(x=>Math.abs(x.getBoundingClientRect().top-items[0].getBoundingClientRect().top)<2).length,items[0].clientWidth,items.some(el=>el.scrollWidth>el.clientWidth+1||el.scrollHeight>el.clientHeight+1)]})()");
     result.WriteLine(value);
     if(value.EndsWith("true]"))throw new Exception("overflow");
     await Script($"if([...document.querySelectorAll('.node-card')].filter(x=>Math.abs(x.getBoundingClientRect().top-document.querySelector('.node-card').getBoundingClientRect().top)<2).length!=={expected}) throw Error('columns')");
    }
    await Screen("routes");
    await Script("document.querySelector('.directory').scrollIntoView({block:'start',behavior:'instant'})");
    await Screen("cards");
    await Columns(3);
    await Script("if(document.querySelectorAll('.node-card').length!==9)throw Error('card count');document.querySelector('.star').focus();list(true);if(!document.activeElement.matches('.star'))throw Error('focus')");
    Width=MinWidth;Height=MinHeight;
    await Script("d.ui.Theme='dark';appearance()");
    await Script("document.querySelector('.directory').scrollIntoView({block:'start',behavior:'instant'})");
    await Screen("dark");
    await Columns(2);
    await Script("if(document.documentElement.scrollWidth>innerWidth||[...document.querySelectorAll('.node-card')].some(el=>el.scrollWidth>el.clientWidth+1||el.scrollHeight>el.clientHeight+1))throw Error('overflow')");
    if(Environment.GetCommandLineArgs().Contains("--views")){
     int i=0,failed=0;
     async Task Check(string action,bool modal=false){
      var id="v"+(++i).ToString("D2");
      var answer=await web.ExecuteScriptAsync("(()=>{try{if(activeDialog)hide();"+action+";return 'ok'}catch(e){return String(e)}})()");
      await Task.Delay(220);
      var state=await web.ExecuteScriptAsync("""
       (()=>{
        const box=document.querySelector('#modal aside'),el=box||$('app'),r=el.getBoundingClientRect()
        const error=/\b(undefined|NaN|\[object Object\])\b/.test(el.innerText)?'invalid text':(!r.width||!r.height||!el.innerText.trim()||el.scrollWidth>el.clientWidth+2||document.documentElement.scrollWidth>innerWidth+2||box&&(r.bottom>innerHeight+2||r.top< -2))?'overflow/blank':''
        return [!!box,error,document.querySelector('#dialogTitle')?.innerText||page]
       })()
       """);
      bool ok=answer=="\"ok\""&&state.StartsWith(modal?"[true,\"\",":"[false,\"\",");
      result.WriteLine($"{id} {(ok?"OK":"ERROR")} {answer} {state} {action.Split('(')[0]}");
      if(!ok)failed++;
      using var file=File.Create(Store.FileOf(id+".png"));
      await web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
     }
     Width=1140;Height=840;await Task.Delay(300);
     await Script("""
      d.ui.Theme='light';appearance();d.runtime.core='HiProx-Core-1.2.1+Mihomo-1.19.33';d.port=7890;d.count=45;d.busy=false
      d.sources[0].remote=true;d.log=['14:05    内核已启动']
      d.monitor={fresh:true,available:true,epoch:1,asOf:new Date().toISOString(),rows:[{id:'test',host:'example.org',process:'Browser',network:'tcp',line:'东京 02',start:new Date().toISOString(),chain:'MAIN',up:1024,down:2048}]}
      d.websites.sites=[{name:'GitHub',host:'github.com',selected:true}]
      window.chrome.webview.postMessage=msg=>{window.lastOp=msg}
      receive({...d})
      $('foot-port').click()
      if(window.lastOp?.op!=='copyRuntimePort'||window.lastOp.port!==7890)throw Error('port request')
      """);
     foreach(var pg in new[]{"home","lines","subs","rules","connections","diagnostics","stats","vault","events","tools","settings"})await Check("go('"+pg+"')");
     int panes=int.Parse(await web.ExecuteScriptAsync("document.querySelectorAll('.prefpane').length"));
     for(int p=1;p<panes;p++)await Check($"setPrefTab({p})");
     foreach(var action in new[]{
      "resolverPanel()","auditConfirm()","speedBudgetPanel()","runtimeDetails()","exitDialog()","privacyInfo()","palette()","customize()","schedules()","strategyDialog()","configureHealth()","clearHistory()","modeHelp()","d.global=false;changeMode(true)","d.global=true;changeMode(false)","d.global=false;d.tun=false;tunDialog()","d.tun=true;tunDialog()","d.tun=false;detailedIce()","udpHelp()",
      "displayNotice({names:['notice.CHANGELOG.md'],key:'notice.CHANGELOG.md',text:'HiProx 4.5.0'})","legacyPrompt()","uninstallPrompt()","uninstallPrompt();$('purgeData').checked=true;removeInstalled()","showSupport()","showAppUpdate({version:'4.5.0',current:'4.4.1',path:'HiProx-Setup.exe',hash:'a'.repeat(64),token:'test'})",
      "go('subs');addSource()","addSource('','L1')","editRemark(0)","showShare(0)","exportId='L0';intakeResult({request:intakeSeq,data:{text:'proxies: []',qr:''}})",
      "go('lines');details('L0')","logs()","routing()","filters()","showLineReport('L0')","showLineReport('L0');reportResult({id:'L0',request:lineReport?.serial,generation:d.generation,entries:[],observations:0,day:0,week:0,n:0,sites:0})",
      "go('diagnostics');siteDetail('github.com')","siteSettings()",
      "go('connections');document.querySelector('[data-monitor=close]').click()","document.querySelector('[data-monitor=rule]').click()",
      "go('rules');openRuleTemplate(0)","editRule(-1)","editingRules=[{Type:'DOMAIN',Value:'example.org',Action:'MAIN',Enabled:true}];editRule(0)",
      "ruleRequest={task:'save',generation:d.generation};ruleReply({id:ruleId,kind:'rulePreview',rows:editingRules,warnings:[]})",
      "ruleDirty=true;go('home')","ruleDirty=false;go('settings');dirty=true;go('home')","dirty=false;exitPanel()","receive({kind:'removeConfirmation',name:'示例订阅',impact:'正在使用此来源：主线路、备用线路。将重新校验线路，连接可能中断，出口 IP 可能变化。',id:1})"
     })await Check(action,true);
     foreach(var op in new[]{"vaultExport","vaultImport","vaultUpload","vaultDownload"})await Check($"go('vault');vaultOpen('{op}')");
     await Check("go('settings');toast('已保存')");
     await Check("receive({...d,dead:true,monitor:{available:false,rows:[]}});go('connections')");
     await Task.Delay(2800);
     await Check("receive({...d,dead:false});go('settings');$('foot').scrollIntoView({block:'end'});if(!$('foot').innerText.includes('HiProx Core 1.2.1')||!$('foot').innerText.includes('127.0.0.1:7890'))throw Error('footer')");
     await Check("document.querySelector('.foot-count').click();if(page!=='connections')throw Error('navigation')");
     await Check("$('foot-core').click()",true);
     await Script("if(activeDialog)hide()");
     await Script("""
      if(!d.smartDns)throw Error('DNS state missing')
      const sample={...d.smartDns,plan:{...d.smartDns.plan,Enabled:true},applied:false,verified:false,running:false}
      if(!resolverStatus(sample).includes('待启动')||!resolverStatus({...sample,applied:true}).includes('待验证')||resolverStatus({...sample,applied:true,verified:true})!=='已生效')throw Error('DNS states')
      """);
     result.WriteLine("DNS states PASS");
     void SaveVisual(System.Windows.Window w,string name){
      w.UpdateLayout();
      var image=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(w.ActualWidth),(int)Math.Ceiling(w.ActualHeight),96,96,System.Windows.Media.PixelFormats.Pbgra32);
      image.Render(w);var enc=new System.Windows.Media.Imaging.PngBitmapEncoder();enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
      using var file=File.Create(Store.FileOf(name+".png"));enc.Save(file);result.WriteLine("OK "+name);
     }
     pref.Ui.Mini=true;pref.Ui.HideFull=false;
     UpdateMini(true,"已连接");mini.Refresh(pref.Ui,true,"已连接 · 规则",new Line{Name="东京 02 · 日常"},"1.2 MB/s","32 KB/s");await Task.Delay(350);SaveVisual(mini,"mini");mini.Hide();
     UpdateMini(false,"未接管");await Task.Delay(300);SaveVisual(mini,"idle");mini.Hide();
     var menu=tray.ContextMenuStrip;
     menu.Show(new System.Drawing.Point(50,50));await Task.Delay(300);
     using(var snap=new System.Drawing.Bitmap(menu.Width,menu.Height)){menu.DrawToBitmap(snap,menu.ClientRectangle);snap.Save(Store.FileOf("tray.png"),System.Drawing.Imaging.ImageFormat.Png);}
     menu.Close();result.WriteLine("OK tray");
     var closer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
     closer.Tick+=(_,_)=>{closer.Stop();foreach(var w in System.Windows.Application.Current.Windows.Cast<System.Windows.Window>().ToArray())if(w!=this&&w!=mini&&w.IsVisible){SaveVisual(w,"notice");w.Close();}};
     closer.Start();AppNotice.Show("启动失败","请检查用户数据目录是否可写，关闭其他实例后重试。",this,allowRetry:true);
     if(Environment.OSVersion.Platform==PlatformID.Win32NT&&Environment.GetCommandLineArgs().Contains("--pickers")){
      [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetLastActivePopup(IntPtr owner);
      [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr handle,out System.Drawing.Rectangle bounds);
      [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PostMessageW(IntPtr handle,uint msg,IntPtr w,IntPtr l);
      var owner=new System.Windows.Interop.WindowInteropHelper(this).Handle;
      void InspectPicker(string name,Action show){
       var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(1500)};
       bool seen=false;
       timer.Tick+=(_,_)=>{
        var h=GetLastActivePopup(owner);
        if(h==owner||h==IntPtr.Zero||!GetWindowRect(h,out var rect))return;
        try{
         using var snap=new System.Drawing.Bitmap(rect.Width-rect.X,rect.Height-rect.Y);
         using(var g=System.Drawing.Graphics.FromImage(snap))g.CopyFromScreen(rect.X,rect.Y,0,0,snap.Size);
         snap.Save(Store.FileOf(name+".png"),System.Drawing.Imaging.ImageFormat.Png);
         seen=true;
        }finally{PostMessageW(h,0x10,IntPtr.Zero,IntPtr.Zero);}
       };
       timer.Start();try{show();}finally{timer.Stop();}
       result.WriteLine((seen?"OK ":"ERROR ")+name);
       if(!seen)failed++;
      }
      InspectPicker("baksave",()=>new Microsoft.Win32.SaveFileDialog{Title="导出 HiProx 密码加密备份",FileName=$"HiProx-{DateTime.Now:yyyyMMdd-HHmmss}.hiprox",Filter="HiProx 加密备份|*.hiprox"}.ShowDialog(this));
      InspectPicker("bakopen",()=>new Microsoft.Win32.OpenFileDialog{Title="选择 HiProx 密码加密备份",Filter="HiProx 加密备份|*.hiprox;*.proxyhelm;*.leemon|所有文件|*.*"}.ShowDialog(this));
      InspectPicker("nodefile",()=>new Microsoft.Win32.OpenFileDialog{Title="导入订阅或节点配置",Filter="节点配置|*.yaml;*.yml;*.json;*.txt;*.conf"}.ShowDialog(this));
      InspectPicker("logsave",()=>new Microsoft.Win32.SaveFileDialog{Title="导出 HiProx 网络诊断报告",FileName=$"HiProx-report-{DateTime.Now:yyyyMMdd-HHmmss}.txt",Filter="文本|*.txt"}.ShowDialog(this));
      #if !NET6_0
      InspectPicker("dataopen",()=>new Microsoft.Win32.OpenFolderDialog{Title="选择旧版 HiProx 的 data 文件夹"}.ShowDialog(this));
      #endif
      using var folder=new System.Windows.Forms.FolderBrowserDialog{Description="选择安装文件夹"};
      InspectPicker("dir",()=>folder.ShowDialog(new PickerOwner(owner)));
     }
     if(failed>0)throw new Exception("Views failed "+failed);
    }
    result.WriteLine("PASS");return;
   }
   await Screen("first");
   var elapsed=System.Diagnostics.Stopwatch.StartNew();busy=true;await Apply(new Pref{Sources=Store.Local(),Interval=10});busy=false;Render();
   result.WriteLine("sources "+pref.Sources.Count+" nodes "+live.Lines.Count+" excluded "+live.Lines.Count(x=>x.Excluded));
   result.WriteLine("startup ms "+elapsed.ElapsedMilliseconds);
   await Screen("home");
   for(int i=0;i<500&&live.Lines.Any(l=>!l.Excluded&&l.Q.LastAt==default);i++)await Task.Delay(100);
   result.WriteLine("initial scan ms "+elapsed.ElapsedMilliseconds+" peak "+live.Peak);
   if(live.Peak<10||live.Peak>15||live.Lines.Any(l=>!l.Excluded&&l.Q.LastAt==default))throw new Exception("scan failed");
   if(live.Routes[0].Active==null)throw new Exception("no active");
   var main=live.Routes[0].Active;var t=main.Q.LastAt;
   await Script("go('lines')");await Screen("lines");
   Width=MinWidth;Height=MinHeight;await Screen("narrow");
   await Script("if(document.documentElement.scrollWidth>innerWidth||document.getElementById('list').scrollWidth>document.getElementById('list').clientWidth)throw Error()");
   Width=1150;Height=855;
   await Script("document.querySelector('.star').click()");
   await Task.Delay(450);if(pref.Favorites.Count!=1)throw new Exception("favorite");
   await Script("choose(1);if(document.querySelectorAll('.station').length!==1)throw Error();choose(0);document.getElementById('q').focus();search='zzzzzzz';list();if(document.querySelector('.station'))throw Error();search='';list()");
   var before=live;
   var favorite=pref.Favorites.Single();
   await Script("go('subs');editRemark(0);$('remark').value='常用线路';saveRemark(0)");
   for(int i=0;i<30&&pref.Sources[0].Remark!="常用线路";i++)await Task.Delay(100);
   if(Store.Load<Pref>("settings.bin").Sources[0].Remark!="常用线路"||live!=before||live.Routes[0].Active!=main||!pref.Favorites.Contains(favorite))throw new Exception("remark persistence");
   await Screen("remarks");
   await Script("go('lines');search='常用线路';list();if(!document.querySelector('.origin')||[...document.querySelectorAll('.origin')].some(x=>x.textContent!=='常用线路'))throw Error();search='';list();if(![80,81,151,251,401].every((ms,i)=>latency({ms}).includes('rank'+(5-i))))throw Error()");
   result.WriteLine("remarks, search, colors PASS");
   await Screen("catalog");
   await Script("details(d.active)");await Screen("details");
   await Script("hide();filters()");await Screen("filter");
   await Script("go('subs')");await Screen("subs");
   await Script("go('settings')");await Screen("settings");
   await Script("document.getElementById('auto').click();go('home');if(!activeDialog||page!=='settings')throw Error();hide();document.getElementById('auto').click();dirty=false");
   await Script("routing()");await Screen("routing");
   await Script("go('home')");
   Hide();for(int i=0;i<28&&main.Q.LastAt==t;i++)await Task.Delay(1000);
   if(main.Q.LastAt==t)throw new Exception("background probe stalled");
   result.WriteLine("hidden probe "+main.Q.History.Length);
   Show();Render();await Screen("live");
   using var http=new HttpClient(new HttpClientHandler{Proxy=new WebProxy("http://127.0.0.1:"+live.Port)}){Timeout=TimeSpan.FromSeconds(15)};
   using var response=await http.GetAsync("https://www.gstatic.com/generate_204");
   result.WriteLine("proxy "+(int)response.StatusCode);
   if(response.StatusCode!=HttpStatusCode.NoContent)throw new Exception("proxy check");
   var old=live;
   try{await Apply(new Pref{Sources={new Source("invalid","","proxies: []",DateTime.UtcNow)}});throw new Exception("accepted invalid subscription");}
   catch(InvalidDataException){if(live!=old||live.Dead)throw;}
   result.WriteLine("rollback PASS");
   await Script("go('lines');filters();document.querySelector('[data-ex=\"地区/香港\"]').click();applyEx()");
   for(int i=0;i<90&&generation<2;i++)await Task.Delay(500);
   if(live==old||live.Dead||live.Lines.Any(x=>x.Region=="香港"&&!x.Excluded))throw new Exception("filter reload failed");
   var retained=live.Routes[0].Pool.FirstOrDefault(x=>x.Signature==main.Signature);
   result.WriteLine(retained==null?"previous excluded by filter":retained.Q.Failures>=3?"previous failed 3 checks":"retention checked");
   if(retained!=null&&retained.Q.Failures<3&&live.Routes[0].Active?.Signature!=main.Signature)throw new Exception("selection lost");
   result.WriteLine("filter reload "+live.Lines.Count(x=>x.Excluded));
   if(log.Any(l=>l.Contains("界面错误")))throw new Exception("frontend error");
   await Script("go('home')");await Screen("after");
   await Script("go('lines')");await Screen("filtered");
   await Script("send('rescan')");
   await Task.Delay(450);
   if(!live.Scanning||live.Pending>15)throw new Exception("rescan scheduling");
   result.WriteLine("rescan pending "+live.Pending);
   result.WriteLine("PASS");
  }catch(Exception ex){result.WriteLine(ex.GetType()+" "+ex.Message+" "+ex.StackTrace);Environment.ExitCode=1;}
  finally{Quit();}
 }
}
