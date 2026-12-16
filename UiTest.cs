using Microsoft.Web.WebView2.Core;
partial class Shell {
 async void VisualTest(){
  using var result=new StreamWriter(Store.FileOf("ui.txt")){AutoFlush=true};
  try{
   var web=view.CoreWebView2;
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
