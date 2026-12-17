using System.Globalization;
using System.Net.Sockets;
static class UdpInfo {
 public static string Normalize(string raw){
  if(!IPAddress.TryParse(raw,out var ip))return "";
  if(ip.IsIPv4MappedToIPv6)ip=ip.MapToIPv4();
  if(IPAddress.IsLoopback(ip))return "";
  var bytes=ip.GetAddressBytes();
  if(ip.AddressFamily==AddressFamily.InterNetwork){
   if(bytes[0] is 0 or 10 or 127 or >=224||
     bytes[0]==192&&bytes[1]==168||bytes[0]==169&&bytes[1]==254||
     bytes[0]==100&&bytes[1] is >=64 and <=127||bytes[0]==172&&bytes[1] is >=16 and <=31||
     bytes[0]==198&&bytes[1] is 18 or 19)return "";
  }else if((bytes[0]&0xe0)!=0x20)return "";
  return ip.ToString();
 }
 public static string Country(MaxMind.Db.Reader db,string ip){
  if(ip=="")return "未知";
  var row=db.Find<Dictionary<string,object>>(IPAddress.Parse(ip));
  if(row==null)return "未知";
  object code=row.GetValueOrDefault("country");
  if(code is IDictionary<string,object> country)code=country.TryGetValue("iso_code",out var value)?value:null;
  var iso=code?.ToString()?.ToUpperInvariant();
  if(iso==null||!Regex.IsMatch(iso,"^[A-Z]{2}$"))return "未知";
  try{return new RegionInfo(iso).DisplayName+" · "+iso;}
  catch(ArgumentException){return iso;}
 }
}
partial class Shell {
 object udpReport;
 static async Task<string> PublicIp(HttpClient client,bool v6,CancellationToken stop){
  try{
   var body=await client.GetStringAsync(v6?"https://api6.ipify.org/":"https://api.ipify.org/",stop);
   var ip=UdpInfo.Normalize(body.Trim());
   return ip.Contains(':')==v6?ip:"";
  }catch(Exception ex)when(ex is HttpRequestException or OperationCanceledException or IOException){return "";}
 }
 async Task CheckUdp(JsonElement m){
  var key=m.GetProperty("path").GetString();
  if(key!=PathKey||live==null||live.Dead)throw new InvalidDataException("线路已变化，请重新检测");
  var addresses=m.GetProperty("addresses").EnumerateArray().Take(16).Select(x=>UdpInfo.Normalize(x.GetString())).Where(x=>x!="").Distinct().ToArray();
  bool direct=m.TryGetProperty("direct",out var flag)&&flag.ValueKind==JsonValueKind.True;
  if(direct&&(live.TunOn||!owned))throw new InvalidDataException("仅在系统代理已开启且本程序 TUN 已关闭时支持直连对照");
  var groups=addresses.Select(x=>x.Contains(':')).Distinct().OrderBy(x=>x).ToArray();
  using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(7));
  using var client=HealthClient(live.MainProbePort);
  client.MaxResponseContentBufferSize=256;
  using var raw=direct?new HttpClient(new HttpClientHandler{UseProxy=false,UseCookies=false,AllowAutoRedirect=false}){MaxResponseContentBufferSize=256}:null;
  bool ready=connectedNow&&live.Routes[0].Active!=null;
  var comparisons=await Task.WhenAll(groups.Select(async v6=>{
   var proxy=ready?PublicIp(client,v6,timeout.Token):Task.FromResult("");
   var baseline=ready&&direct?PublicIp(raw,v6,timeout.Token):Task.FromResult("");
   await Task.WhenAll(proxy,baseline);
   return new{family=v6?"IPv6":"IPv4",addresses=addresses.Where(x=>x.Contains(':')==v6).ToArray(),reference=await proxy,direct=await baseline};
  }));
  if(quitting||key!=PathKey||live==null||live.Dead)throw new InvalidDataException("检测期间线路发生变化，请重测");
  var places=new Dictionary<string,string>();
  try{
   using var db=new MaxMind.Db.Reader(Store.FileOf("Country.mmdb"));
   foreach(var ip in addresses.Concat(comparisons.SelectMany(g=>new[]{g.reference,g.direct})).Where(x=>x!="").Distinct())places[ip]=UdpInfo.Country(db,ip);
  }catch(Exception ex){Log("离线归属地查询失败 · "+Shell.ErrorHint(ex));}
  udpReport=new{key,comparisons,direct,places,time=DateTime.Now.ToString("HH:mm:ss")};
 }
}
