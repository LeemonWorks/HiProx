using System.IO.Pipes;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

static class TunService {
 internal const string FileName="HiProxService.exe";
 static string Helper=>Path.Combine(AppContext.BaseDirectory,FileName);
 static string Folder=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"HiProxTun");
 internal static bool Installed=>Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\HiProxTun","ImagePath",null)!=null;
 [DllImport("kernel32.dll",SetLastError=true)]
 static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle handle,out uint id);
 [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
 static extern IntPtr OpenSCManager(string machine,string database,uint access);
 [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
 static extern IntPtr OpenService(IntPtr scm,string name,uint access);
 [DllImport("advapi32.dll")]
 static extern bool QueryServiceStatusEx(IntPtr service,int level,[Out]uint[] data,int size,out int needed);
 [DllImport("advapi32.dll")]
 static extern bool CloseServiceHandle(IntPtr handle);
 static uint ServicePid(){
  var scm=OpenSCManager(null,null,1);
  if(scm==IntPtr.Zero)return 0;
  try{
   var service=OpenService(scm,"HiProxTun",4);
   if(service==IntPtr.Zero)return 0;
   try{
    uint[] state=new uint[9];
    return QueryServiceStatusEx(service,0,state,36,out _)&&state[1]==4?state[7]:0;
   }finally{CloseServiceHandle(service);}
  }finally{CloseServiceHandle(scm);}
 }
 static string Digest(string path){
  using var f=File.OpenRead(path);
  using var hash=SHA256.Create();
  return Convert.ToHexString(hash.ComputeHash(f));
 }
 internal static string Status(){
  if(!Installed)return "未安装";
  return ServicePid()==0?"未运行":"运行中";
 }
 internal static bool Matches(){
  try{
   if(ServicePid()==0||Digest(Helper)!=Digest(Path.Combine(Folder,FileName)))return false;
   using var owner=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Folder,"owner.json")));
   var b=owner.RootElement;
   using var identity=WindowsIdentity.GetCurrent();
   return b.GetProperty("SID").GetString()==identity.User.Value&&
    string.Equals(b.GetProperty("App").GetString(),Environment.ProcessPath,StringComparison.OrdinalIgnoreCase)&&
    b.GetProperty("Hash").GetString()==Digest(Environment.ProcessPath);
  }catch(Exception e)when(e is IOException or JsonException or KeyNotFoundException or UnauthorizedAccessException){return false;}
 }
 internal static async Task Manage(bool remove){
  if(remove&&!Installed)return;
  using var check=File.OpenRead(Helper);
  Engine.CheckInput(check,"ServiceHash");
  try{
   using var install=Process.Start(new ProcessStartInfo(Helper,remove?"remove":"install "+Environment.ProcessId){
    Verb="runas",UseShellExecute=true,WorkingDirectory=AppContext.BaseDirectory});
   await install.WaitForExitAsync().ConfigureAwait(false);
   if(install.ExitCode!=0)throw new InvalidDataException("网络服务操作失败，请检查安装目录和系统权限");
   if(!remove){
    for(int i=0;i<50&&ServicePid()==0;i++)await Task.Delay(100).ConfigureAwait(false);
    if(!Matches())throw new InvalidDataException("未确认网络服务启动，请在诊断页修复服务");
   }
  }catch(System.ComponentModel.Win32Exception e)when(e.NativeErrorCode==1223){
   throw new InvalidDataException("已取消网络服务授权，未开启 TUN");
  }
 }
 internal static async Task<NamedPipeClientStream> Connect(byte[] request,CancellationToken ct){
  var pipe=new NamedPipeClientStream(".","HiProx.Tun.1",PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification);
  try{
   await pipe.ConnectAsync(3500,ct);
   if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out uint pid)||pid==0||pid!=ServicePid())
    throw new InvalidDataException("无法验证网络服务身份");
   await pipe.WriteAsync(request.AsMemory(),ct);
   byte[] reply=new byte[1];
   if(await pipe.ReadAsync(reply.AsMemory(),ct)!=1||reply[0]!=1)throw new InvalidDataException("网络服务拒绝请求，请在诊断页修复");
   return pipe;
  }catch{pipe.Dispose();throw;}
 }
}

partial class Engine {
 internal bool ServiceTun=>PrepareTun&&!Admin();
 NamedPipeClientStream tunPipe;
 Task<int> serviceEnd;
 byte[] tunRequest;
 string uplink;
 // Strict routing blocks port 53 from the unprivileged worker. Use encrypted
 // endpoints for built-in public resolvers, without rewriting saved profiles.
 internal static string TunResolver(string server)=>server switch{
  "223.5.5.5" or "udp://223.5.5.5" or "tcp://223.5.5.5"=>"https://223.5.5.5/dns-query",
  "119.29.29.29" or "udp://119.29.29.29" or "tcp://119.29.29.29"=>"https://doh.pub/dns-query",
  "1.1.1.1" or "1.0.0.1" or "8.8.8.8" or "8.8.4.4"=>"https://"+server+"/dns-query",
  _=>server
 };
 internal Task<DnsReading> MeasureResolver(int group,string server,bool intercepted,CancellationToken token)=>
  intercepted?DnsProbe.MeasureThroughCore(group,server,PrepareTun?TunResolver(DnsProbe.Format(server)):server,Api,token,
   windowsMain:PrepareTun&&group==1&&!Pref.DirectMode)
   :DnsProbe.Measure(group,server,token);
 internal void ConfigureTunResolvers(Map dns){
  var automatic=Pref.SmartDns.Enabled&&Pref.SmartDns.Picks.Length==3;
  if(!automatic&&Strategy.NameServers().Length==0){
   dns["nameserver"]=new[]{"https://223.5.5.5/dns-query","https://1.1.1.1/dns-query"};
   if(Strategy.NameServers(true).Length==0)dns["proxy-server-nameserver"]=dns["nameserver"];
  }
  foreach(var key in new[]{"nameserver","direct-nameserver","proxy-server-nameserver"})
   if(dns.GetValueOrDefault(key) is string[] group)dns[key]=group.Select(TunResolver).Distinct().ToArray();
  if(automatic&&!Pref.DirectMode&&dns.GetValueOrDefault("nameserver") is string[] foreign)
   dns["nameserver"]=foreign.Select(server=>server+"#MAIN").ToArray();
  if(dns.GetValueOrDefault("nameserver-policy") is Map policy)
   foreach(var key in policy.Keys.ToArray())if(policy[key] is string server)policy[key]=TunResolver(server);
  // Bootstrapping a DoH hostname via ordinary DNS would reintroduce the loop.
  dns["default-nameserver"]=new[]{"https://223.5.5.5/dns-query","https://1.1.1.1/dns-query"};
 }
 [DllImport("iphlpapi.dll")]
 static extern int GetBestInterface(uint address,out uint index);
 internal static bool ViaTun(IPAddress address){
  if(address.AddressFamily!=AddressFamily.InterNetwork||
     GetBestInterface(BitConverter.ToUInt32(address.GetAddressBytes(),0),out uint id)!=0)return false;
  return NetworkInterface.GetAllNetworkInterfaces().Any(n=>n.Name==DeviceName&&n.OperationalStatus==OperationalStatus.Up&&
    n.Supports(NetworkInterfaceComponent.IPv4)&&n.GetIPProperties().GetIPv4Properties()?.Index==id);
 }
 // A controller delay measurement can succeed even when desktop traffic fails.
 // Leave the socket unbound and reject routes that would bypass the adapter.
 internal async Task<bool> CheckDesktopPath(string url,CancellationToken token){
  if(!TunOn||Closed||!Uri.TryCreate(url,UriKind.Absolute,out var target)||target.Scheme!="https")return false;
  using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token,checkStop.Token);
  timeout.CancelAfter(8000);
  using var client=new HttpClient(new SocketsHttpHandler{
   UseProxy=false,UseCookies=false,AllowAutoRedirect=false,
   ConnectCallback=async (context,ct)=>{
    var ep=context.DnsEndPoint;
    var addresses=await Dns.GetHostAddressesAsync(ep.Host,ct);
    var ips=addresses.Where(ViaTun).ToArray();
    if(ips.Length==0)throw new IOException("请求没有经过 HiProx TUN");
    var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
    try{
     await socket.ConnectAsync(ips,ep.Port,ct);
     if(!ViaTun(((IPEndPoint)socket.RemoteEndPoint).Address))throw new IOException("路由发生变化");
     return new NetworkStream(socket,true);
    }catch{socket.Dispose();throw;}
   }
  });
  try{
   using var response=await client.GetAsync(target,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
   return response.StatusCode==HttpStatusCode.NoContent&&TunOn&&!AdapterMissing();
  }catch(Exception ex)when(ex is HttpRequestException or IOException or OperationCanceledException or NetworkInformationException){return false;}
 }
 internal async Task<bool> DesktopPathReady(CancellationToken token){
  if(await CheckDesktopPath(TestUrl,token))return true;
  token.ThrowIfCancellationRequested();
  return await CheckDesktopPath(Alternate,token);
 }
 string Uplink(){
  if(GetBestInterface(0x01010101,out uint id)==0){
   var adapter=NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n=>n.Name!=DeviceName&&n.Supports(NetworkInterfaceComponent.IPv4)&&n.GetIPProperties().GetIPv4Properties()?.Index==id);
   if(adapter!=null)return adapter.Name;
  }
  throw new InvalidDataException("未找到可用的出口网卡，请检查当前网络");
 }
 void ConfigureBridge(Map cfg,int apiPort){
  if(OrderedRules(Pref).Any(x=>x.Rule.Type=="PROCESS-NAME"))throw new InvalidDataException("服务模式不支持进程名规则，请关闭 TUN 后再应用");
  uplink??=Uplink();
  cfg["interface-name"]=uplink;
  var listeners=(List<Map>)cfg["listeners"];
  var used=listeners.Select(x=>(int)x["port"]).Append(apiPort).ToHashSet();
  int Next(){int port;do{port=FreePort(Port);}while(!used.Add(port));return port;}
  int socks=Next(),dns=Next();
  string password=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
  listeners.Add(new(){["type"]="socks",["name"]="TUN-IN",["listen"]="127.0.0.1",["port"]=socks,
   ["udp"]=true,["users"]=new[]{new{username="tun",password}}});
  var resolver=(Map)cfg["dns"];
  resolver["listen"]="127.0.0.1:"+dns;
  resolver["enhanced-mode"]="redir-host";
  tunRequest=JsonSerializer.SerializeToUtf8Bytes(new{Port=socks,Dns=dns,Password=password,Stack=Strategy.TunStack,
   Strategy.Mtu,Timeout=Strategy.UdpTimeout,Strategy.IPv6});
 }
 void ReleaseBridge(){
  tunPipe?.Dispose();tunPipe=null;serviceEnd=null;
 }
 async Task SetBridge(bool enable){
  using var timeout=CancellationTokenSource.CreateLinkedTokenSource(checkStop.Token);
  timeout.CancelAfter(14000);
  if(enable){
   if(!await Task.Run(TunService.Matches))throw new InvalidDataException("请先在诊断页安装或修复网络服务");
   tunPipe=await TunService.Connect(tunRequest,timeout.Token);
   serviceEnd=tunPipe.ReadAsync(new byte[1],0,1);
  }else{TunOn=false;ReleaseBridge();}
  try{
   for(int i=0;i<60;i++){
    await Task.Delay(150,timeout.Token);
    if(enable&&serviceEnd?.IsCompleted!=false)throw new InvalidDataException("网络服务已断开，请检查网卡驱动");
    if(AdapterUp()==enable){TunOn=enable;return;}
   }
   throw new InvalidDataException("未确认 TUN 网卡状态，请在诊断页检查服务");
  }catch{ReleaseBridge();throw;}
 }
}
