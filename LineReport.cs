using System.Net.Http.Json;

partial class Engine {
 internal static ExitObservation ParseLookup(JsonElement data,DateTime time){
  if(!data.TryGetProperty("success",out var ok)||ok.ValueKind!=JsonValueKind.True||
     !data.TryGetProperty("ip",out var raw)||!IPAddress.TryParse(raw.GetString(),out var address)||IPAddress.IsLoopback(address))
   throw new InvalidDataException("出口查询未返回可用信息");
  var conn=data.GetProperty("connection");
  return new(time,address.ToString(),data.GetProperty("country_code").GetString()??"",
   conn.GetProperty("isp").GetString()??"",conn.TryGetProperty("asn",out var asn)&&asn.TryGetInt64(out long id)?"AS"+id:"");
 }
 internal async Task<ExitObservation> LookupExit(Line line){
  if(Closed||Dead||line.Excluded||!Lines.Contains(line)||checkPorts.Count==0)throw new InvalidDataException("请选择可用线路");
  using var timeout=CancellationTokenSource.CreateLinkedTokenSource(checkStop.Token);
  timeout.CancelAfter(10000);
  var token=timeout.Token;
  int lane=checkPorts.Count-1;
  using var response=await Api.PutAsJsonAsync("proxies/CHECK"+lane,new{name=line.Id},token);
  response.EnsureSuccessStatusCode();
  using var client=new HttpClient(new HttpClientHandler{Proxy=new WebProxy("http://127.0.0.1:"+checkPorts[lane]),AllowAutoRedirect=false,UseCookies=false}){MaxResponseContentBufferSize=16384};
  string body=await client.GetStringAsync("https://ipwho.is/?fields=success,ip,country_code,connection",token);
  using var doc=JsonDocument.Parse(body);
  return ParseLookup(doc.RootElement,DateTime.UtcNow);
 }
}
partial class Shell {
 async Task LineReport(Line line,bool lookup){
  var t=line.Track;
  string error="";
  if(lookup){
   try{
    var info=await live.LookupExit(line);
    if(quitting)return;
    if(t.Observe(info))Log("节点出口 IP 已变化，保持当前线路");
    journalDirty=true;
   }catch(Exception ex)when(ex is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException or KeyNotFoundException or InvalidOperationException){
    error="查询失败，保留原记录 · "+Explain(ex);
   }
  }
  if(quitting)return;
  var now=DateTime.UtcNow;
  t.Refresh(now);
  string Stamp(DateTime dt)=>dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
  var msg=new{kind="lineReport",generation,id=line.Id,error,score=t.Score,n=t.Attempts,good=t.Success,jitter=t.Jitter,mean=t.Mean,
   sites=t.Services,rate=t.SiteRate,observations=t.IpSamples,day=t.Changes.Count(x=>x>=now.AddDays(-1)),week=t.Changes.Count,
   since=t.Exits.Count==0?0:(int)Math.Max(0,(t.LastSeen-t.Exits[0].At).TotalMinutes),
   seen=t.LastSeen==default?"":Stamp(t.LastSeen),entries=t.Exits.Select(x=>new{time=Stamp(x.At),ip=x.Ip,region=x.Region,asn=x.Asn,provider=x.Provider}),
   cooldown=(int)Math.Max(0,Math.Ceiling((t.Until-now).TotalMinutes)),recover=t.RecoveredCount,required=t.Recovered(now)?0:t.Required};
  view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(msg));
 }
}
