record SiteResult(string Host,string State,int Ms,int Code);
static class SiteProbe {
 internal static readonly Dictionary<string,string> Catalog=new(){
  ["claude.ai"]="Claude",["chatgpt.com"]="ChatGPT",["gemini.google.com"]="Gemini",
  ["www.google.com"]="Google",["www.youtube.com"]="YouTube",["github.com"]="GitHub",
  ["x.com"]="X",["www.wikipedia.org"]="Wikipedia",["www.bing.com"]="Bing",["www.microsoft.com"]="Microsoft"
 };
 internal static string Validate(string h){
  if(Catalog.ContainsKey(h))return h;
  h=UserRule.Domain(h);
  if(!h.Contains('.')||h.EndsWith(".local")||h.EndsWith(".localhost"))throw new InvalidDataException("请输入公网域名");
  return h;
 }
 internal static async Task<SiteResult> Read(HttpClient client,string host,CancellationToken token,int seconds=6){
  host=Validate(host);
  using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
  limit.CancelAfter(TimeSpan.FromSeconds(seconds));
  var clock=Stopwatch.StartNew();
  try{
   using var request=new HttpRequestMessage(HttpMethod.Get,"https://"+host+"/");
   request.Headers.CacheControl=new(){NoStore=true,NoCache=true};
   using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,limit.Token);
   int code=(int)response.StatusCode;
   string state=code switch{
    >=200 and <300=>"已响应",>=300 and <400=>"跳转",401=>"需登录",403=>"访问受限",
    429=>"限流",>=500=>"服务异常",_=>"HTTP "+code
   };
   return new(host,state,Math.Max(1,(int)clock.ElapsedMilliseconds),code);
  }catch(OperationCanceledException){return new(host,"超时",0,0);}
  catch(Exception ex)when(ex is IOException or HttpRequestException){return new(host,"连接失败",0,0);}
 }
 internal static async Task Batch(HttpClient client,Pref prefs,Action<SiteResult> report,CancellationToken token,string only=null){
  using var slots=new SemaphoreSlim(5);
  var rules=prefs.Global?new List<UserRule>():prefs.Rules;
  var targets=prefs.SiteHosts.Distinct().Where(h=>(only==null||only==h)).ToArray();
  await Task.WhenAll(targets.Select(async host=>{
   await slots.WaitAsync(token);
   try{
    var rule=UserRule.Match(rules,host);
    var result=rule>=0&&rules[rule].Action=="REJECT"?new SiteResult(host,"规则拦截",0,0):await Read(client,host,token,prefs.Ui.WebTimeout);
    if(!token.IsCancellationRequested)report(result);
   }finally{slots.Release();}
  }));
 }
}
partial class Shell {
 readonly Dictionary<string,(SiteResult result,DateTime time)> siteResults=new();
 readonly HashSet<string> pendingSites=new();
 CancellationTokenSource siteRun;
 DateTime nextSites;
 string sitePath,singleSite;
 void ResetSites(){
  siteRun?.Cancel();siteRun=null;siteResults.Clear();pendingSites.Clear();sitePath=null;nextSites=default;
 }
 object SiteState(){
  bool valid=live is {Dead:false}&&sitePath==PathKey;
  var now=DateTime.UtcNow;
  return new{interval=pref.SiteSeconds,single=valid&&siteRun!=null?singleSite:null,running=valid&&siteRun!=null,sites=pref.SiteHosts.Concat(SiteProbe.Catalog.Keys).Distinct().Select(h=>new KeyValuePair<string,string>(h,SiteProbe.Catalog.GetValueOrDefault(h,h))).Select(x=>{
   bool selected=pref.SiteHosts.Contains(x.Key);
   var item=valid?siteResults.GetValueOrDefault(x.Key):default;
   return new{host=x.Key,name=x.Value,selected,pending=valid&&pendingSites.Contains(x.Key),
    result=item.result,age=item.result==null?-1:Math.Max(0,(int)(now-item.time).TotalSeconds),
    time=item.result==null?"":item.time.ToLocalTime().ToString("HH:mm:ss")};
  })};
 }
 void SitePulse(){
  if(smoke||quitting)return;
  if(sitePath!=null&&sitePath!=PathKey)ResetSites();
  if(live?.ReduceProbes!=true&&Scene!="pause"&&!busy&&siteRun==null&&pref.SiteSeconds>0&&pref.SiteHosts.Count>0&&connectedNow&&DateTime.UtcNow>=nextSites)StartSites();
 }
 async void StartSites(string only=null){
  if(only!=null&&(!pref.SiteHosts.Contains(only)))throw new InvalidDataException("请选择已启用的网站");
  var core=live;
  if(quitting||smoke||core==null||core.Dead||core.Routes[0].Active==null||pref.SiteHosts.Count==0)return;
  string key=PathKey;
  if(sitePath!=key)ResetSites();
  if(siteRun!=null)return;
  using var cts=new CancellationTokenSource();
  siteRun=cts;sitePath=key;
  singleSite=only;
  if(only==null){
   pendingSites.UnionWith(pref.SiteHosts);
   nextSites=DateTime.UtcNow.AddSeconds(Scene=="metered"?Math.Max(60,pref.SiteSeconds):pref.SiteSeconds);
  }else pendingSites.Add(only);
  Render();
  try{
   using var client=new HttpClient(new SocketsHttpHandler{
    Proxy=new WebProxy("http://127.0.0.1:"+core.Port),UseProxy=true,UseCookies=false,
    AllowAutoRedirect=false,MaxResponseDrainSize=0
   }){Timeout=Timeout.InfiniteTimeSpan};
   await SiteProbe.Batch(client,pref,r=>{
    if(!quitting&&siteRun==cts&&live==core&&!core.Dead&&PathKey==key){
     // Only attribute a site when the matched route is known (GEOIP may bypass MAIN).
     int matched=pref.Global?-1:UserRule.Match(pref.Rules,r.Host);
     bool Domain(string suffix)=>r.Host==suffix||r.Host.EndsWith("."+suffix,StringComparison.Ordinal);
     string path=pref.Global?"MAIN":matched>=0?pref.Rules[matched].Action:
      new[]{"google.com","googleapis.com","gstatic.com","google.co.jp","google.com.hk"}.Any(Domain)?(pref.Google==""?"MAIN":"GOOGLE"):
      new[]{"chatgpt.com","openai.com","oaistatic.com","oaiusercontent.com","claude.ai","anthropic.com"}.Any(Domain)?(pref.AI==""?"MAIN":"AI"):"";
     var group=core.Routes.FirstOrDefault(x=>x.Key==path);
     if(group is {Active:not null,Paused:false}){
      group.Active.Track.Service(r.Code is >=200 and <400,DateTime.UtcNow);journalDirty=true;
     }
     siteResults[r.Host]=(r,DateTime.UtcNow);pendingSites.Remove(r.Host);
    }
   },cts.Token,only);
  }catch(OperationCanceledException)when(cts.IsCancellationRequested){}
  catch(Exception ex){if(!quitting)Log("网站检测失败 · "+Explain(ex));}
  finally{
   if(siteRun==cts){
    siteRun=null;pendingSites.Clear();
    if(!quitting)Render();
   }
  }
 }
}
