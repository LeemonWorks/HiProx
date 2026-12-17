record SiteResult(string Host,string State,int Ms,int Code,SiteStages Stages=null,SiteRoute Route=null);
static partial class SiteProbe {
 internal static string Validate(string h){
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
   using var request=Request(host);
   using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,limit.Token);
   int code=(int)response.StatusCode;
   return new(host,Status(code),Math.Max(1,(int)clock.ElapsedMilliseconds),code);
  }catch(OperationCanceledException){return new(host,"超时",0,0);}
  catch(Exception ex)when(ex is IOException or HttpRequestException){return new(host,"连接失败",0,0);}
 }
 internal static HttpRequestMessage Request(string host)=>new(HttpMethod.Get,"https://"+host+"/"){
  Version=HttpVersion.Version11,VersionPolicy=HttpVersionPolicy.RequestVersionExact,
  Headers={CacheControl=new(){NoStore=true,NoCache=true}}
 };
 internal static string Status(int code)=>code switch{
  >=200 and <300=>"已响应",>=300 and <400=>"跳转",401=>"需登录",403=>"访问受限",
  429=>"限流",>=500=>"服务异常",_=>"HTTP "+code
 };
 internal static Task Batch(HttpClient client,Pref prefs,Action<SiteResult> report,CancellationToken token,string only=null)=>
  Batch(prefs,host=>{
   int rule=prefs.Global?-1:UserRule.Match(prefs.Rules,host);
   return rule>=0&&prefs.Rules[rule].Action=="REJECT"?Task.FromResult(new SiteResult(host,"规则拦截",0,0)):
    Read(client,host,token,prefs.Ui.WebTimeout);
  },report,token,only);

 internal static async Task Batch(Pref prefs,Func<string,Task<SiteResult>> read,Action<SiteResult> report,CancellationToken token,string only=null){
  using var slots=new SemaphoreSlim(5);
  var targets=prefs.SiteHosts.Distinct().Where(h=>(only==null||only==h)).ToArray();
  await Task.WhenAll(targets.Select(async host=>{
   await slots.WaitAsync(token);
   try{
    var result=await read(host);
    if(!token.IsCancellationRequested)report(result);
   }finally{slots.Release();}
  }));
 }

 internal static string Policy(IEnumerable<string> rules,string host,string process){
  // Use the compiled order. IP/GEOIP rules cannot run on a hostname without potentially leaking DNS.
  foreach(var rule in rules){
   var parts=rule.Split(',');
   if(parts[0]=="MATCH")return parts[1];
   if(parts[0]=="DOMAIN-KEYWORD"&&host.Contains(parts[1],StringComparison.OrdinalIgnoreCase)||
      parts[0]=="DOMAIN"&&host==parts[1]||
      parts[0]=="DOMAIN-SUFFIX"&&(host==parts[1]||host.EndsWith("."+parts[1],StringComparison.Ordinal))||
      parts[0]=="PROCESS-NAME"&&parts[1].Equals(process,StringComparison.OrdinalIgnoreCase))return parts[2];
  }
  return "REJECT";
 }

 internal static string Recommend(IEnumerable<SiteSample> samples)=>
  samples.GroupBy(x=>x.Id).Where(group=>group.Count()==2&&group.All(x=>
   x.Result.Route?.Id==x.Id&&x.Result.Code is >=200 and <400&&x.Result.Ms>0))
   .OrderByDescending(group=>group.Count(x=>x.Result.Code<300))
   .ThenBy(group=>group.Average(x=>x.Result.Ms)).ThenBy(group=>group.Key,StringComparer.Ordinal)
   .FirstOrDefault()?.Key;
}
partial class Shell {
 readonly Dictionary<string,(SiteResult result,DateTime time)> siteResults=new();
 readonly Dictionary<string,(SiteResult result,DateTime time)> siteDirect=new();
 readonly Dictionary<string,SiteComparison> siteComparisons=new();
 readonly HashSet<string> pendingSites=new();
 CancellationTokenSource siteRun;
 DateTime nextSites;
 string sitePath,singleSite,siteMode;
 void ResetSites(){
  siteRun?.Cancel();siteResults.Clear();siteDirect.Clear();siteComparisons.Clear();
  pendingSites.Clear();sitePath=null;nextSites=default;
 }
 object SiteState(){
  bool valid=live is {Dead:false}&&sitePath==PathKey;
  bool ready=live is {Dead:false,SiteReady:true}&&live.Routes[0].Active!=null;
  var now=DateTime.UtcNow;
  bool running=siteRun!=null;
  return new{interval=pref.SiteSeconds,single=valid&&running?singleSite:null,running,mode=valid&&running?siteMode:null,
   ready,directReady=ready&&!live.TunOn,
   candidates=ready?live.Lines.Where(Engine.SiteEligible).Select(x=>new{id=x.Id,name=x.Name}).ToArray():null,
   sites=pref.SiteHosts.Concat(SiteProbe.Catalog.Keys).Concat(SiteProbe.Presets.Keys).Distinct().Select(host=>{
   var preset=SiteProbe.Presets.GetValueOrDefault(host);
   bool selected=pref.SiteHosts.Contains(host);
   var item=valid?siteResults.GetValueOrDefault(host):default;
   var direct=valid?siteDirect.GetValueOrDefault(host):default;
   return new{host,name=SiteProbe.Catalog.GetValueOrDefault(host,preset.Name??host),icon=preset.Icon,
    selected,pending=valid&&pendingSites.Contains(host),
     result=item.result,age=item.result==null?-1:Math.Max(0,(int)(now-item.time).TotalSeconds),
     time=item.result==null?"":item.time.ToLocalTime().ToString("HH:mm:ss"),
     direct=direct.result,directTime=direct.result==null?"":direct.time.ToLocalTime().ToString("HH:mm:ss"),
     comparison=valid?siteComparisons.GetValueOrDefault(host):null};
   })};
 }
 void SitePulse(){
  if(smoke||quitting)return;
  if(sitePath!=null&&sitePath!=PathKey)ResetSites();
  if(live?.ReduceProbes!=true&&Scene!="pause"&&!busy&&siteRun==null&&pref.SiteSeconds>0&&pref.SiteHosts.Count>0&&connectedNow&&DateTime.UtcNow>=nextSites)StartSites();
 }
 void StartSites(string only=null){
  if(only!=null&&!pref.SiteHosts.Contains(only))throw new InvalidDataException("请选择已启用的网站");
  RunSites(only,"routed");
 }

 bool SiteCommand(string op,JsonElement message){
  if(op is not ("siteDirect" or "siteCompare" or "siteCancel"))return false;
  if(op=="siteCancel"){
   if(siteMode=="compare")siteRun?.Cancel();
   return true;
  }
  string host=SiteProbe.Validate(MonitorText(message,"host"));
  var core=live;
  if(core is not {Dead:false,SiteReady:true}||core.Routes[0].Active==null||siteRun!=null)
   throw new InvalidDataException("网站检测通道尚未就绪或正忙");
  if(!pref.SiteHosts.Contains(host))throw new InvalidDataException("请选择已启用的网站");
  string process=Path.GetFileName(Environment.ProcessPath);
  if(SiteProbe.Policy(Engine.BuildRules(pref),host,process)=="REJECT")
   throw new InvalidDataException("网站已被规则拦截");
  if(op=="siteDirect"){
   if(core.TunOn||!message.TryGetProperty("confirmed",out var confirmed)||confirmed.ValueKind!=JsonValueKind.True)
    throw new InvalidDataException("直连检测需关闭本程序 TUN 并明确确认");
   if(!SiteProbe.DirectDomain(host))throw new InvalidDataException("该域名不适合直接交给系统 DNS");
   RunSites(host,"direct");
  }else{
   if(!message.TryGetProperty("ids",out var ids)||ids.ValueKind!=JsonValueKind.Array||ids.GetArrayLength() is <2 or >4)
    throw new InvalidDataException("请选择 2–4 条不同的线路");
   var lines=ids.EnumerateArray().Select(id=>id.ValueKind==JsonValueKind.String?
    core.Lines.FirstOrDefault(x=>x.Id==id.GetString()&&Engine.SiteEligible(x)):null).ToArray();
   if(lines.Any(x=>x==null)||lines.DistinctBy(x=>x.Signature).Count()!=lines.Length)
    throw new InvalidDataException("请选择 2–4 条不同且支持代理解析的线路");
   RunSites(host,"compare",lines);
  }
  return true;
 }

 async void RunSites(string only,string mode,Line[] comparison=null){
  var core=live;
  if(quitting||smoke||core is not {Dead:false,SiteReady:true}||core.Routes[0].Active==null||pref.SiteHosts.Count==0)return;
  string key=PathKey;
  if(sitePath!=key)ResetSites();
  if(siteRun!=null)return;
  using var cts=CancellationTokenSource.CreateLinkedTokenSource(core.SiteLifetime);
  siteRun=cts;sitePath=key;
  singleSite=only;siteMode=mode;
  var settings=pref;
  int seconds=settings.Ui.WebTimeout;
  if(mode=="routed"&&only==null){
   pendingSites.UnionWith(pref.SiteHosts);
   nextSites=DateTime.UtcNow.AddSeconds(Scene=="metered"?Math.Max(60,pref.SiteSeconds):pref.SiteSeconds);
  }else if(mode=="routed")pendingSites.Add(only);
  bool Current()=>!quitting&&!cts.IsCancellationRequested&&siteRun==cts&&live==core&&!core.Dead&&PathKey==key;
   Dictionary<string,string> names=null;
  async Task<SiteResult> Routed(string host,Task<SiteProxy> binding){
   var proxy=await binding;
   if(!Current()||proxy==null)return new(host,"无法准备探测线路",0,0);
   return await SiteProbe.Measure(host,proxy,seconds,cts.Token,(source,token)=>ObserveSite(core,host,proxy,source,names,token));
  }
   try{
    if(mode!="direct")names=core.Lines.ToDictionary(x=>x.Id,x=>x.Name,StringComparer.Ordinal);
   Render();
   if(mode=="direct"){
    var result=await SiteProbe.Measure(only,null,seconds,cts.Token);
    if(Current())siteDirect[only]=(result,DateTime.UtcNow);
   }else if(mode=="compare"){
    var samples=new List<SiteSample>();
    for(int round=0;round<2;round++){
     foreach(var line in comparison){
      if(!Current())return;
      var result=await Routed(only,core.BindSite(Engine.SiteCompareGroup,line,cts.Token));
      samples.Add(new(line.Id,line.Name,result));
     }
    }
    if(Current())siteComparisons[only]=new(DateTime.UtcNow,samples.ToArray(),SiteProbe.Recommend(samples));
   }else{
    var rules=Engine.BuildRules(settings);
    string process=Path.GetFileName(Environment.ProcessPath);
    var active=core.Routes.Where(x=>!x.Paused&&!x.SelectorUncertain).ToDictionary(x=>x.Key,x=>x.Active);
    var bindings=new Dictionary<string,Task<SiteProxy>>();
    await SiteProbe.Batch(settings,host=>{
     cts.Token.ThrowIfCancellationRequested();
     string group=SiteProbe.Policy(rules,host,process);
     string blocked=group switch{
      "REJECT"=>"规则拦截","DIRECT"=>"已跳过直连规则",
      _=>active.GetValueOrDefault(group) is not Line line?"等待线路":
       !Engine.SiteEligible(line)?"线路不支持代理解析":null
     };
     if(blocked!=null)return Task.FromResult(new SiteResult(host,blocked,0,0));
     if(!bindings.TryGetValue(group,out var binding))
      bindings[group]=binding=core.BindSite(group,active[group],cts.Token);
     return Routed(host,binding);
    },r=>{
     if(!Current())return;
     var line=r.Route==null?null:core.Lines.FirstOrDefault(x=>x.Id==r.Route.Id);
     var now=DateTime.UtcNow;
     if(line!=null){line.Track.Service(r.Code is >=200 and <400,now);journalDirty=true;}
     siteResults[r.Host]=(r,now);pendingSites.Remove(r.Host);
    },cts.Token,only);
   }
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
