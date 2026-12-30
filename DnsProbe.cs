using System.Net.Sockets;
using System.Net.Security;
using System.Buffers.Binary;
using System.Net.Http.Headers;
using System.Text.Json;

record DnsReading(string Group,string Server,int Ms,int Connect,string Error,double Score=0,int Rate=0,int Jitter=0,int Failures=0);
static class DnsProbe {
 internal static readonly string[] Hosts={"www.baidu.com","github.com","www.microsoft.com"};
 internal static readonly string[] Groups={"国内","国外","节点"};
 internal static readonly string[] Defaults={"223.5.5.5 119.29.29.29 https://dns.alidns.com/dns-query","https://1.1.1.1/dns-query https://8.8.8.8/dns-query tls://9.9.9.9 https://dns.alidns.com/dns-query https://doh.pub/dns-query","119.29.29.29 223.5.5.5 https://1.1.1.1/dns-query"};
 internal static string[] Servers(string raw){
  var entries=raw.Split(new[]{' ', ',', '，','\n','\t','\r'},StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
  if(entries.Length is <1 or >6)throw new InvalidDataException("每组请填写 1–6 个 DNS");
  foreach(var s in entries){
   if(IPAddress.TryParse(s,out _))continue;
   if(s.Length>512||!Uri.TryCreate(s,UriKind.Absolute,out var u)||u.Scheme is not ("https" or "tls" or "tcp" or "udp")
     ||u.Host==""||u.UserInfo!=""||u.Fragment!=""||s.Contains('\\')||u.Port==0||
     (u.Scheme!="https"&&u.PathAndQuery!="/"))throw new InvalidDataException("DNS 支持 IP、udp://、tcp://、tls:// 或 HTTPS DoH");
  }
  return entries;
 }
 internal static string Format(string s)=>IPAddress.TryParse(s,out var ip)&&ip.AddressFamily==AddressFamily.InterNetworkV6?$"[{ip}]":s;
 static byte[] Question(string host,int id){
  var data=new List<byte>{(byte)(id>>8),(byte)id,1,0,0,1,0,0,0,0,0,0};
  foreach(var label in host.Split('.')){data.Add((byte)label.Length);data.AddRange(Encoding.ASCII.GetBytes(label));}
  data.AddRange(new byte[]{0,0,1,0,1});return data.ToArray();
 }
 internal static IPAddress Answer(byte[] b,byte[] q){
  int U(int i)=>BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i,2));
  if(b.Length<q.Length||U(0)!=((q[0]<<8)|q[1])||(U(2)&0xfa0f)!=0x8000||U(4)!=1||!q.AsSpan(12).SequenceEqual(b.AsSpan(12,q.Length-12)))
   throw new InvalidDataException("无效应答或域名解析失败");
  int pos=q.Length;
  for(int n=0;n<U(6);n++){
   while(pos<b.Length){
    int size=b[pos++];if(size==0)break;
    if(size>=192){pos++;break;}
    if(size>63)throw new InvalidDataException();
    pos+=size;
   }
   int length=U(pos+8);
   if(U(pos)==1&&U(pos+2)==1&&length==4)return new IPAddress(b.AsSpan(pos+10,4));
   pos+=10+length;
  }
  throw new InvalidDataException("无 IPv4 应答");
 }
 static async Task<byte[]> Read(Stream s,int size,CancellationToken ct){
  byte[] bytes=new byte[size];
  for(int offset=0;offset<size;){
   int count=await s.ReadAsync(bytes.AsMemory(offset),ct);
   if(count==0)throw new EndOfStreamException();
   offset+=count;
  }
  return bytes;
 }
 internal static async Task<IPAddress> Resolve(string server,string host,CancellationToken ct){
  var u=new Uri(IPAddress.TryParse(server,out _)?"udp://"+Format(server):server);
  var q=Question(host,u.Scheme=="https"?0:RandomNumberGenerator.GetInt32(65536));
  if(u.Scheme=="https"){
   using var http=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false}){MaxResponseContentBufferSize=65535};
   http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-message"));
   using var req=new ByteArrayContent(q);
   req.Headers.ContentType=new MediaTypeHeaderValue("application/dns-message");
   using var r=await http.PostAsync(u,req,ct);
   r.EnsureSuccessStatusCode();
   return Answer(await r.Content.ReadAsByteArrayAsync(ct),q);
  }
  string name=u.IdnHost;
  int port=u.Port>0?u.Port:u.Scheme=="tls"?853:53;
  if(u.Scheme=="udp"){
   var ip=IPAddress.TryParse(name,out var found)?found:(await Dns.GetHostAddressesAsync(name,ct)).First();
   using var udp=new UdpClient(ip.AddressFamily);
   udp.Connect(ip,port);
   await udp.SendAsync(q.AsMemory(),ct);
   var reply=(await udp.ReceiveAsync(ct)).Buffer;
   if(reply.Length<4||(reply[2]&2)==0)return Answer(reply,q);
  }
  using var client=new TcpClient();
  await client.ConnectAsync(name,port,ct);
  using var ssl=u.Scheme=="tls"?new SslStream(client.GetStream()):null;
  if(ssl!=null)await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost=name},ct);
  Stream channel=(Stream)ssl??client.GetStream();
  await channel.WriteAsync(new byte[]{0,(byte)q.Length},ct);
  await channel.WriteAsync(q,ct);
  int len=BinaryPrimitives.ReadUInt16BigEndian(await Read(channel,2,ct));
  return Answer(await Read(channel,len,ct),q);
 }
 internal static bool Public(IPAddress ip){
  var a=ip.GetAddressBytes();
  return a.Length==4&&a[0] is not (0 or 10 or 127)&&a[0]<224&&!(a[0]==169&&a[1]==254)
   &&!(a[0]==172&&a[1]>=16&&a[1]<32)&&!(a[0]==192&&a[1]==168)&&!(a[0]==100&&a[1]>=64&&a[1]<128)
   &&!(a[0]==198&&a[1] is 18 or 19);
 }
 internal static async Task<DnsReading> MeasureThroughCore(int group,string server,string effectiveServer,HttpClient control,
  CancellationToken token,bool foreignProxy=false,bool windowsMain=false){
  using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
  deadline.CancelAfter(TimeSpan.FromSeconds(6));
  try{
   var scope=windowsMain?"windows-foreign-probe":foreignProxy?"foreign-probe":"tun-probe&group="+group;
   var path="dns/query?hiprox-resolver="+scope+"&server="+Uri.EscapeDataString(Format(effectiveServer));
   using var response=await control.GetAsync(path,deadline.Token).ConfigureAwait(false);
   using var data=JsonDocument.Parse(await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false));
   if(response.IsSuccessStatusCode&&data.RootElement.TryGetProperty("resolve_ms",out var resolve)&&
      data.RootElement.TryGetProperty("connect_ms",out var connect))
    return new DnsReading(Groups[group],server,resolve.GetInt32(),connect.GetInt32(),"");
   var reason=data.RootElement.TryGetProperty("message",out var message)?message.GetString():null;
   return new DnsReading(Groups[group],server,0,0,reason??"Core 未确认完成 DNS 验证");
  }catch(Exception error)when(!token.IsCancellationRequested&&
   error is HttpRequestException or JsonException or IOException or OperationCanceledException or ObjectDisposedException){
   return new DnsReading(Groups[group],server,0,0,"Core DNS 验证失败 · "+error.GetType().Name);
  }
 }
 internal static async Task<DnsReading> Measure(int group,string server,CancellationToken token){
  using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);stop.CancelAfter(5500);
  var sw=Stopwatch.StartNew();int ms=0;var host=Hosts[group];
  try{
   var ip=await Resolve(server,host,stop.Token);
   ms=Math.Max(1,(int)sw.ElapsedMilliseconds);
   if(!Public(ip))throw new InvalidDataException("非公网应答");
   sw.Restart();
   using var tcp=new TcpClient(ip.AddressFamily);
   await tcp.ConnectAsync(ip,443,stop.Token);
   using var tls=new SslStream(tcp.GetStream());
   await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost=host},stop.Token);
   return new(Groups[group],server,ms,Math.Max(1,(int)sw.ElapsedMilliseconds),"");
  }catch(Exception ex)when(!token.IsCancellationRequested){
   return new(Groups[group],server,ms,0,ex is InvalidDataException?ex.Message:(ms>0?"HTTPS 验证失败":"解析失败")+" · "+ex.GetType().Name);
  }
 }
}
