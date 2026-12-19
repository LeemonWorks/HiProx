using System.Net.Sockets;

record ProbeResult(string Host,string State,int Ms,string Ip="",string Region="");
record IpEvent(DateTime Time,string Host,string Ip,string Region,string Route,string Kind,string PreviousIp="",string PreviousRoute="",string RouteKey="");
class ExitBook {
 public List<IpEvent> Events {get;set;}=new();
 public Dictionary<string,int> Changes {get;set;}=new();
 public DateTime Day {get;set;}
 [System.Text.Json.Serialization.JsonIgnore] public int Limit=60;
 public string Observe(ProbeResult sample,string route,DateTime now,string routeKey=""){
  if(sample.Ip=="")return "";
  if(Day!=now.Date){Changes.Clear();Day=now.Date;}
  var old=Events.FirstOrDefault(x=>x.Host==sample.Host);
  bool changedRoute=old!=null&&(!string.IsNullOrEmpty(old.RouteKey)&&routeKey!=""?old.RouteKey!=routeKey:old.Route!=route);
  string kind=old==null?"首次观察":changedRoute?"线路变化":
   old.Ip==sample.Ip?"":old.Ip.Contains(':')!=sample.Ip.Contains(':')?"地址族变化":"出口变化";
  if(kind=="出口变化")Changes[sample.Host]=Changes.GetValueOrDefault(sample.Host)+1;
  if(kind!=""){
   Events.Insert(0,new(now,sample.Host,sample.Ip,sample.Region,route,kind,old?.Ip??"",old?.Route??"",routeKey));
   var excess=Events.Where(x=>x.Host==sample.Host).Skip(Limit).FirstOrDefault();
   if(excess!=null)Events.Remove(excess);
  }
  return kind;
 }
}
static class Health {
 internal static ProbeResult Parse(string host,int code,int ms,string body){
  string state=code switch{403=>"访问受限",429=>"请求受限",>=500=>"服务端错误",>=300 and <400=>"发生重定向",>=400=>"HTTP "+code,_=>"已响应"};
  if(code==200&&host=="status.claude.com"){
   try{
    using var data=JsonDocument.Parse(body);
    if(data.RootElement.TryGetProperty("status",out var status)&&status.TryGetProperty("indicator",out var indicator))
     state=indicator.GetString() switch{"none"=>"官方正常","minor"=>"部分异常","major"=>"重大故障","critical"=>"严重故障","maintenance"=>"维护中",_=>"状态未知"};
    else state="状态未知";
   }catch(Exception e)when(e is JsonException or InvalidOperationException){state="状态未知";}
  }
  if(code==200&&host is "claude.ai" or "api.anthropic.com" or "chatgpt.com" or "www.cloudflare.com"){
   var lines=body.Split('\n',StringSplitOptions.TrimEntries);
   string Field(string key)=>lines.FirstOrDefault(x=>x.StartsWith(key+"=",StringComparison.Ordinal))?[(key.Length+1)..]??"";
   var region=Field("loc");
   if(Field("h")==host&&IPAddress.TryParse(Field("ip"),out var address)&&!IPAddress.IsLoopback(address)
      &&!address.Equals(IPAddress.Any)&&!address.Equals(IPAddress.IPv6Any)&&!address.IsIPv6LinkLocal)
    return new(host,"已观测",ms,address.ToString(),Regex.IsMatch(region,"^[A-Z]{2}$")?region:"");
   state="未返回出口";
  }
  return new(host,state,ms);
 }
 internal static async Task<ProbeResult> Read(HttpClient client,string host,CancellationToken token){
  var clock=Stopwatch.StartNew();
  try{
   string path=host switch{"status.claude.com"=>"/api/v2/status.json","www.google.com"=>"/generate_204","gemini.google.com"=>"/",_=>"/cdn-cgi/trace"};
   using var request=new HttpRequestMessage(host=="gemini.google.com"?HttpMethod.Head:HttpMethod.Get,"https://"+host+path);
   request.Headers.CacheControl=new(){NoCache=true,NoStore=true};
   using var res=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
   string body="";
   if(res.StatusCode==HttpStatusCode.OK&&request.Method==HttpMethod.Get&&host!="www.google.com"){
    using var stream=await res.Content.ReadAsStreamAsync(token);
    byte[] buf=new byte[16384];int n=0;
    while(n<buf.Length){
     var read=await stream.ReadAsync(buf.AsMemory(n),token);
     if(read==0)break;
     n+=read;
    }
    if(n<buf.Length)body=Encoding.UTF8.GetString(buf,0,n);
   }
   return Parse(host,(int)res.StatusCode,(int)clock.ElapsedMilliseconds,body);
  }catch(OperationCanceledException){return new(host,"超时",0);}
  catch(Exception e)when(e is IOException or HttpRequestException){return new(host,"连接失败",0);}
 }
}
partial class Shell {
 ExitBook book=new();
 readonly Dictionary<string,int> exitAlerts=new();
 DateTime nextExitAlert;
 bool exitAlertSent;
 readonly Dictionary<string,ProbeResult> samples=new();
 readonly Dictionary<string,(string ip,DateTime start,int count)> streaks=new();
 DateTime due,measured,expandedAt;
 CancellationTokenSource probing;
 Engine measuredCore;
 Line measuredLine;
 string systemDns="";
 static Line ClaudeLine(Engine e)=>(e?.Routes.FirstOrDefault(r=>r.Key==e.WebPolicy)??e?.Routes.FirstOrDefault())?.Active;
 int measuredRevision;
 void CancelHealth(){
  cancelledProbe=probing;probing?.Cancel();
  due=default;measuredCore=null;samples.Clear();streaks.Clear();exitAlerts.Clear();exitAlertSent=false;expandedAt=default;measured=default;systemDns="";
 }
 object HealthState(){
  var current=live!=null&&live==measuredCore&&live.Revision==measuredRevision&&measuredLine==ClaudeLine(live)&&!live.Dead;
  string Stability(string host){
   if(!current||!streaks.TryGetValue(host,out var value))return "";
   var span=measured-value.start;
   return value.count<2?"本轮首次观测":$"连续 {value.count} 次相同 · {(int)span.TotalMinutes} 分 {span.Seconds} 秒";
  }
  return new{age=current?Math.Max(0,(int)(DateTime.Now-measured).TotalSeconds):-1,
   unstable=current&&exitAlerts.Values.Any(count=>count>=3),
   webSamples=current?streaks.GetValueOrDefault("claude.ai").count:0,apiSamples=current?streaks.GetValueOrDefault("api.anthropic.com").count:0,
   webRoute=live?.RouteLabel(live.WebPolicy),apiRoute=live?.RouteLabel(live.ApiPolicy),webSpan=Stability("claude.ai"),apiSpan=Stability("api.anthropic.com"),reference=pref.ReferenceCheck,interval=pref.MonitorSeconds,running=probing!=null,valid=current,
   checkedAt=current?measured.ToString("HH:mm:ss"):"",fullAt=current&&expandedAt!=default?expandedAt.ToString("HH:mm:ss"):"",
   dns=systemDns,results=current?samples.Values.ToArray():Array.Empty<ProbeResult>(),
   refChanges=book.Day==DateTime.Today?book.Changes.GetValueOrDefault("www.cloudflare.com"):0,
   webChanges=book.Day==DateTime.Today?book.Changes.GetValueOrDefault("claude.ai"):0,
   apiChanges=book.Day==DateTime.Today?book.Changes.GetValueOrDefault("api.anthropic.com"):0,
   history=book.Events.Select(x=>new{time=x.Time.ToString("MM-dd HH:mm:ss"),host=x.Host,previous=x.PreviousIp,previousRoute=x.PreviousRoute,ip=x.Ip,region=x.Region,route=x.Route,kind=x.Kind})};
 }
 void HealthPulse(){
  if(smoke||quitting||live==null||live.Dead||pref.MonitorSeconds<=0||!connectedNow){
   if(due!=default)CancelHealth();
   return;
  }
  if(probing==null&&!busy&&(DateTime.UtcNow>=due||measuredCore!=live||live.Revision!=measuredRevision||measuredLine!=ClaudeLine(live)))RunHealth(false);
 }
 static HttpClient HealthClient(int port)=>new(new HttpClientHandler{
  Proxy=new WebProxy("http://127.0.0.1:"+port),UseProxy=true,UseCookies=false,AllowAutoRedirect=false
 }){Timeout=Timeout.InfiniteTimeSpan};
 async void RunHealth(bool full){
  var e=live;var line=ClaudeLine(e);
  if(probing!=null||e==null||line==null||e.Dead||quitting)return;
  if(e!=measuredCore||e.Revision!=measuredRevision||line!=measuredLine)CancelHealth();
   using var cts=CancellationTokenSource.CreateLinkedTokenSource(e.SiteLifetime);
   cts.CancelAfter(TimeSpan.FromSeconds(10));
  probing=cts;
  try{
   using var client=HealthClient(e.Port);
   using var reference=pref.ReferenceCheck&&e.WebPolicy is ("AI" or "MAIN")?HealthClient(e.WebPolicy=="MAIN"?e.MainProbePort:e.ReferencePort):null;
   string[] hosts=full?["claude.ai","api.anthropic.com","status.claude.com","chatgpt.com"]:["claude.ai","api.anthropic.com"];
   var revision=e.Revision;
   var requests=hosts.Select(host=>Health.Read(client,host,cts.Token)).ToList();
   if(reference!=null)requests.Add(Health.Read(reference,"www.cloudflare.com",cts.Token));
   var results=await Task.WhenAll(requests);
   if(quitting||e!=live||e.Dead||revision!=e.Revision||line!=ClaudeLine(e)||probing!=cts||(!full&&(!connectedNow||pref.MonitorSeconds==0)))return;
   if(cancelledProbe==cts)return;
   var now=DateTime.Now;
   if(pref.MonitorSeconds==0||!connectedNow||(now-measured).TotalSeconds>pref.MonitorSeconds+20||now<measured){streaks.Clear();exitAlerts.Clear();exitAlertSent=false;}
   measuredCore=e;measuredRevision=revision;measuredLine=line;measured=now;
   if(full)expandedAt=measured;
   bool changed=false;
   foreach(var result in results){
    samples[result.Host]=result;
    if(result.Host is not ("claude.ai" or "api.anthropic.com" or "www.cloudflare.com"))continue;
    string policy=result.Host=="api.anthropic.com"?e.ApiPolicy:e.WebPolicy;
    var route=e.Routes.FirstOrDefault(r=>r.Key==policy)?.Active;
    book.Limit=pref.Ui.History;
    var kind=book.Observe(result,e.RouteLabel(policy),measured,route?.Signature??policy);
    if(kind=="线路变化")streaks.Remove(result.Host);
    if(result.Ip=="")streaks.Remove(result.Host);
    else if(streaks.TryGetValue(result.Host,out var prior)&&prior.ip==result.Ip)
     streaks[result.Host]=(prior.ip,prior.start,prior.count+1);
    else streaks[result.Host]=(result.Ip,measured,1);
    changed|=kind!="";
    if(kind=="出口变化")RecordEvent((result.Host=="www.cloudflare.com"?"同线路参考":result.Host)+" 出口 IP 已变化，保持当前线路");
    if(result.Ip==""||kind=="出口变化")exitAlerts[result.Host]=exitAlerts.GetValueOrDefault(result.Host)+1;
    else exitAlerts.Remove(result.Host);
   }
   if(exitAlerts.Count==0)exitAlertSent=false;
   if(pref.NotifyExit&&!exitAlertSent&&exitAlerts.Values.Any(count=>count>=3)&&now>=nextExitAlert&&(IsVisible||tray.Visible)){
    exitAlertSent=true;
    nextExitAlert=now.AddMinutes(15);
    const string warning="服务出口连续变化或检测中断，请查看诊断记录。当前线路未切换。";
    if(IsVisible)Log(warning);
    else if(tray.Visible)tray.ShowBalloonTip(5000,"出口连续异常",warning,System.Windows.Forms.ToolTipIcon.Warning);
   }
   if(changed)Store.Save("exits.bin",book);
  }catch(Exception ex){if(!quitting)Log("诊断异常 · "+Explain(ex));}
  finally{
   if(!quitting&&cancelledProbe!=cts&&pref.MonitorSeconds>0&&connectedNow)due=DateTime.UtcNow.AddSeconds(pref.MonitorSeconds);
   probing=null;cancelledProbe=null;
   if(!quitting)Render();
  }
 }
 CancellationTokenSource cancelledProbe;
 async Task CheckDns(){
  using var limit=new CancellationTokenSource(4000);
  try{
   var found=await Dns.GetHostAddressesAsync("claude.ai",limit.Token);
   systemDns=found.Length==0?"无结果":$"系统解析到 {found.Length} 个地址";
  }catch(Exception ex)when(ex is SocketException or OperationCanceledException){systemDns="系统解析失败或超时";}
 }
}
