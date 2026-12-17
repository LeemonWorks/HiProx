using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

record SiteStages(int? DnsMs,int? TcpMs,int? ConnectMs,int? TlsMs,int? HttpMs,string Failed);
record SiteRoute(string Id,string Name,string Chain);
record SiteProxy(int Port,string Authorization);

static partial class SiteProbe {
 static readonly string[] DirectExcludedSuffixes=["localhost","local","internal","home.arpa","onion","test","invalid","example"];

 internal static async Task<SiteResult> Measure(string host,SiteProxy proxy,int seconds,CancellationToken token,
  Func<int,CancellationToken,Task<SiteRoute>> observe=null){
  host=Validate(host);
  using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
  limit.CancelAfter(TimeSpan.FromSeconds(seconds));
  var deadline=limit.Token;
  var clock=Stopwatch.StartNew();
  int? dns=null,tcp=null,connect=null,tls=null,http=null;
  int mark=0,sourcePort=0,dialed=0;
  string phase=proxy==null?"DNS":"TCP";
  int Lap(){
   int now=(int)clock.ElapsedMilliseconds;
   int elapsed=now-mark;
   mark=now;
   return elapsed;
  }
  Task<SiteRoute> observed=null;
  using var client=new HttpClient(new SocketsHttpHandler{
   UseProxy=false,UseCookies=false,AllowAutoRedirect=false,MaxResponseDrainSize=0,
   SslOptions=new SslClientAuthenticationOptions{
#if !NET6_0
    CertificateChainPolicy=new X509ChainPolicy{
     DisableCertificateDownloads=true,RevocationMode=X509RevocationMode.NoCheck
    }
#endif
   },
   ConnectCallback=async (_,ct)=>{
    // A retry would mix timings and source ports from different connections.
    if(Interlocked.Exchange(ref dialed,1)!=0)throw new IOException("不重试连接");
    using var connectStop=CancellationTokenSource.CreateLinkedTokenSource(ct,deadline);
    var connectToken=connectStop.Token;
    connectToken.ThrowIfCancellationRequested();
    var socket=new Socket(SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
    try{
     if(proxy==null){
      var addresses=await Dns.GetHostAddressesAsync(host,connectToken);
      dns=Lap();
      var publicAddresses=addresses.Where(PublicAddress).ToArray();
      if(publicAddresses.Length==0)throw new IOException("没有可用的公网地址");
      phase="TCP";
      await socket.ConnectAsync(publicAddresses,443,connectToken);
     }else{
      await socket.ConnectAsync(IPAddress.Loopback,proxy.Port,connectToken);
      sourcePort=((IPEndPoint)socket.LocalEndPoint).Port;
     }
     tcp=Lap();
     var stream=new NetworkStream(socket,ownsSocket:true);
     if(proxy!=null){
      phase="CONNECT";
      await ConnectTunnel(stream,host,proxy.Authorization,connectToken);
      connect=Lap();
     }
     phase="TLS";
     return stream;
    }catch{
     socket.Dispose();
     throw;
    }
   },
   PlaintextStreamFilter=(context,_)=>{
    tls=Lap();
    phase="HTTP";
    if(observe!=null&&sourcePort>0&&!deadline.IsCancellationRequested)observed=observe(sourcePort,deadline);
    return ValueTask.FromResult(context.PlaintextStream);
   }
  }){Timeout=Timeout.InfiniteTimeSpan};
  SiteResult Result(string state,int code=0,int ms=0,SiteRoute route=null)=>
   new(host,state,ms,code,new(dns,tcp,connect,tls,http,code==0?phase:null),route);
  try{
   using var request=Request(host);
   using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline);
   http=Lap();
   int ms=Math.Max(1,mark),code=(int)response.StatusCode;
   var route=observed==null?null:await observed;
   if(route==null&&observed!=null&&!deadline.IsCancellationRequested)route=await observe(sourcePort,deadline);
   return Result(Status(code),code,ms,route);
  }catch(OperationCanceledException){
   return Result("超时",route:observed==null?null:await observed);
  }catch(Exception ex)when(ex is IOException or HttpRequestException or SocketException){
   return Result("连接失败",route:observed==null?null:await observed);
  }
 }

 internal static bool PublicAddress(IPAddress ip){
  if(ip.IsIPv4MappedToIPv6)ip=ip.MapToIPv4();
  var bytes=ip.GetAddressBytes();
  if(bytes.Length==16){
   // Global unicast only; skip transition and documentation prefixes.
   return (bytes[0]&0xe0)==0x20&&!(bytes[0]==0x20&&
    (bytes[1]==2||bytes[1]==1&&(bytes[2]<=1||bytes[2]==0x0d&&bytes[3]==0xb8)));
  }
  return (bytes[0],bytes[1],bytes[2]) switch{
   (0 or 10 or 127 or >=224,_,_)=>false,
   (100,>=64 and <=127,_) or (169,254,_) or (172,>=16 and <=31,_)=>false,
   (192,168,_) or (192,0,0 or 2) or (192,88,99)=>false,
   (198,18 or 19,_) or (198,51,100) or (203,0,113)=>false,
   _=>true
  };
 }

 internal static bool DirectDomain(string host)=>!DirectExcludedSuffixes
  .Any(suffix=>host==suffix||host.EndsWith("."+suffix,StringComparison.Ordinal));

 internal static async Task ConnectTunnel(Stream stream,string host,string authorization,CancellationToken token){
  // CONNECT is sent only to the authenticated loopback listener, never to the website.
  var request=Encoding.ASCII.GetBytes($"CONNECT {host}:443 HTTP/1.1\r\nHost: {host}:443\r\nProxy-Authorization: Basic {authorization}\r\n\r\n");
  await stream.WriteAsync(request.AsMemory(),token);
  var header=new byte[4096];
  for(int i=0;i<header.Length;i++){
   if(await stream.ReadAsync(header.AsMemory(i,1),token)==0)break;
   if(i<3||header[i-3]!=13||header[i-2]!=10||header[i-1]!=13||header[i]!=10)continue;
   var line=Encoding.ASCII.GetString(header,0,i+1).Split('\r',2)[0].Split(' ',3);
   if(line.Length>=2&&(line[0] is "HTTP/1.0" or "HTTP/1.1")&&line[1]=="200")return;
   break;
  }
  throw new IOException("本地代理未接受 CONNECT");
 }
}
