using System.Net.Http.Json;

partial class Engine {
 bool lookupRunning;
 internal static ExitObservation ParseLookup(JsonElement data,DateTime time){
   if(data.ValueKind!=JsonValueKind.Object||!data.TryGetProperty("success",out var ok)||ok.ValueKind!=JsonValueKind.True||
      !data.TryGetProperty("ip",out var raw)||raw.ValueKind!=JsonValueKind.String||!IPAddress.TryParse(raw.GetString(),out var address))
    throw new InvalidDataException("出口查询未返回可用信息");
   if(address.IsIPv4MappedToIPv6)address=address.MapToIPv4();
   if(IPAddress.IsLoopback(address)||address.Equals(IPAddress.Any)||address.Equals(IPAddress.IPv6Any)||address.IsIPv6LinkLocal)
    throw new InvalidDataException("出口查询未返回可用信息");
   data.TryGetProperty("connection",out var conn);
   string Text(JsonElement row,string key)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(key,out var value)&&
    value.ValueKind==JsonValueKind.String?value.GetString()??"":"";
   string number=conn.ValueKind==JsonValueKind.Object&&conn.TryGetProperty("asn",out var asn)&&
    asn.ValueKind==JsonValueKind.Number&&asn.TryGetInt64(out long id)&&id>0?"AS"+id:"";
   return new(time,address.ToString(),Text(data,"country_code"),Text(conn,"isp"),number);
 }
  internal async Task<ExitObservation> LookupExit(Line line){
   if(Closed||Dead||lookupRunning||line.Excluded||!Lines.Contains(line)||checkPorts.Count==0)
    throw new InvalidDataException("请选择可用线路，或等待当前查询完成");
   lookupRunning=true;
   try{return await ReadExit(line);}
   finally{lookupRunning=false;}
  }
  async Task<ExitObservation> ReadExit(Line line){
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
  async Task LineReport(Line line,bool lookup,int request){
   var engine=live;
   var reportGeneration=generation;
  var t=line.Track;
  string error="";
  if(lookup){
   try{
     var info=await engine.LookupExit(line);
     if(quitting||engine!=live||reportGeneration!=generation)return;
    if(t.Observe(info))RecordEvent("节点出口 IP 已变化，保持当前线路");
    journalDirty=true;
    }catch(Exception ex)when(ex is HttpRequestException or OperationCanceledException or IOException or JsonException or InvalidDataException or InvalidOperationException){
    error="查询失败，保留原记录 · "+Explain(ex);
   }
  }
   if(quitting||engine!=live||reportGeneration!=generation)return;
  var now=DateTime.UtcNow;
  t.Refresh(now);
  string Stamp(DateTime dt)=>dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
  var msg=new{kind="lineReport",request,generation,id=line.Id,error,score=t.Score,n=t.Attempts,good=t.Success,jitter=t.Jitter,mean=t.Mean,
   sites=t.Services,rate=t.SiteRate,observations=t.IpSamples,day=t.Changes.Count(x=>x>=now.AddDays(-1)),week=t.Changes.Count,
   since=t.Exits.Count==0?0:(int)Math.Max(0,(t.LastSeen-t.Exits[0].At).TotalMinutes),
   seen=t.LastSeen==default?"":Stamp(t.LastSeen),entries=t.Exits.Select(x=>new{time=Stamp(x.At),ip=x.Ip,region=x.Region,asn=x.Asn,provider=x.Provider}),
   cooldown=(int)Math.Max(0,Math.Ceiling((t.Until-now).TotalMinutes)),recover=t.RecoveredCount,required=t.Recovered(now)?0:t.Required};
  view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(msg));
 }
}
