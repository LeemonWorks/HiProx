using System.Globalization;
using System.Net.Http.Json;

record SiteSample(string Id,string Name,SiteResult Result);
record SiteComparison(DateTime At,SiteSample[] Samples,string Recommended);

partial class Engine {
 internal const string SiteCompareGroup="SITE-COMPARE";
 readonly Dictionary<string,SiteProxy> siteListeners=new();
 internal bool SiteReady=>siteListeners.ContainsKey(SiteCompareGroup);
 internal CancellationToken SiteLifetime=>checkStop.Token;
 internal static bool SiteEligible(Line line)=>!line.Excluded&&!line.IsNotice&&SiteForwardsDomain(line.Type);
 internal static bool SiteForwardsDomain(string type)=>type is
  "ss" or "ssr" or "vmess" or "vless" or "trojan" or "http" or "socks5" or "snell" or "anytls" or "hysteria" or "hysteria2" or "tuic";

 // Use fixed-proxy, authenticated loopback listeners. Regular traffic selectors and rules are untouched.
 void ConfigureSiteProbes(List<Map> listeners,List<Map> groups,int apiPort){
  siteListeners.Clear();
  var used=listeners.Select(x=>(int)x["port"]).Append(apiPort).ToHashSet();
  string password=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
  string auth=Convert.ToBase64String(Encoding.ASCII.GetBytes("site:"+password));
  void Add(string key,IEnumerable<Line> pool){
   int port;
   do{port=FreePort(Port);}while(!used.Add(port));
   string group=key==SiteCompareGroup?key:"SITE-"+key;
   groups.Add(new(){["name"]=group,["type"]="select",
    ["proxies"]=pool.Where(SiteEligible).Select(x=>x.Id).Prepend("REJECT").ToArray()});
   listeners.Add(new(){["type"]="http",["name"]=group,["listen"]="127.0.0.1",["port"]=port,
    ["proxy"]=group,["users"]=new[]{new{username="site",password}}});
   siteListeners[key]=new(port,auth);
  }
  foreach(var route in Routes)Add(route.Key,route.Pool);
  Add(SiteCompareGroup,Lines);
 }

 internal async Task<SiteProxy> BindSite(string key,Line line,CancellationToken token){
  token.ThrowIfCancellationRequested();
  if(!siteListeners.TryGetValue(key,out var proxy)||!SiteEligible(line))return null;
  // Drain an in-flight selector update before a new run can start.
  using var limit=CancellationTokenSource.CreateLinkedTokenSource(checkStop.Token);
  limit.CancelAfter(3000);
  try{
   string group=key==SiteCompareGroup?key:"SITE-"+key;
   using var reply=await Api.PutAsJsonAsync("proxies/"+group,new{name=line.Id},limit.Token);
   if(!reply.IsSuccessStatusCode)return null;
  }catch(Exception ex)when(ex is HttpRequestException or OperationCanceledException or ObjectDisposedException or IOException){
   return null;
  }
  token.ThrowIfCancellationRequested();
  return proxy;
 }
}

partial class Shell {
 // Match the same connection tuple the core observed, without relying on the active selection.
 internal static SiteRoute SiteMonitorMatch(JsonElement root,string host,int source,int listener,Dictionary<string,string> names){
  if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("connections",out var rows)||rows.ValueKind!=JsonValueKind.Array)return null;
  string sourcePort=source.ToString(CultureInfo.InvariantCulture),inboundPort=listener.ToString(CultureInfo.InvariantCulture);
  SiteRoute match=null;
  foreach(var item in rows.EnumerateArray()){
   if(item.ValueKind!=JsonValueKind.Object||!item.TryGetProperty("metadata",out var md)||
      MonitorText(md,"host")!=host||MonitorText(md,"network")!="tcp"||MonitorText(md,"sourceIP")!="127.0.0.1"||
      MonitorText(md,"sourcePort")!=sourcePort||MonitorText(md,"inboundPort")!=inboundPort||
      MonitorText(md,"destinationPort")!="443")continue;
   string id=MonitorText(item,"id");
   if(!Guid.TryParseExact(id,"D",out _)||!item.TryGetProperty("chains",out var chain)||chain.ValueKind!=JsonValueKind.Array)
    return null;
   string lineId=chain.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String)
    .Select(x=>x.GetString()).FirstOrDefault(names.ContainsKey);
   if(match!=null||lineId==null)return null;
   var row=MonitorParse(item,id,names);
   match=new(lineId,row.line,row.chain);
  }
  return match;
 }

 static async Task<SiteRoute> ObserveSite(Engine core,string host,SiteProxy proxy,int source,
  Dictionary<string,string> names,CancellationToken token){
  using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
  stop.CancelAfter(350);
  try{
   var snapshot=await core.Api.GetFromJsonAsync<JsonElement>("connections",stop.Token);
   return SiteMonitorMatch(snapshot,host,source,proxy.Port,names);
  }catch(Exception ex)when(ex is HttpRequestException or OperationCanceledException or ObjectDisposedException or IOException or JsonException){
   return null;
  }
 }
}
