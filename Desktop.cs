using System.Windows;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Net.Sockets;
using Microsoft.Win32;
class DesktopPrefs {
 public int ExitPeriod{get;set;}
 public int History{get;set;}=60;
 public int Fast{get;set;}=150;
 public int Good{get;set;}=250;
 public int Slow{get;set;}=400;
 public int Quota{get;set;}=15;
 public int Days{get;set;}=7;
 public int WebTimeout{get;set;}=6;
 public string Layout{get;set;}="route sites mode health";
 public bool LayoutChosen{get;set;}
 public string Color{get;set;}="#7652da";
 public string Theme{get;set;}="system";
 public string Language{get;set;}="zh";
 public string Density{get;set;}="standard";
 public bool Mini{get;set;}
 public bool HideFull{get;set;}=true;
 public bool Private{get;set;}
 public bool Narrow{get;set;}
 public bool TrayRate{get;set;}=true;
 public string Shortcut{get;set;}="k";
 public Dictionary<string,string> Networks{get;set;}=new();
 public void Validate(){
  if(ExitPeriod is not(0 or 30 or 60 or 120 or 300)||History is <1 or >500||Fast<1||Good<=Fast||Slow<=Good||Slow>60000||Quota is <0 or >100||Days is <0 or >365||WebTimeout is <2 or >30||
    Layout==null||Layout.Length>140||!Regex.IsMatch(Color??"","^#[a-fA-F0-9]{6}$")||Networks==null||Networks.Count>128||!Regex.IsMatch(Shortcut??"","^[a-z]$"))throw new InvalidDataException("请检查外观设置、延迟分档及提醒阈值");
 }
}
partial class Shell {
 string toolsResult="",networkId="",networkLabel="未识别";
 volatile bool netChanged=true;
 void InitDesktop(){
  InstallLineTray();
  tray.ContextMenuStrip.Items.Insert(1,new System.Windows.Forms.ToolStripMenuItem("显示 / 隐藏迷你窗",null,(_,_)=>{if(!busy){pref.Ui.Mini=!pref.Ui.Mini;try{Store.Save("settings.bin",pref);}catch(Exception ex){Log(Explain(ex));}DesktopTick();}}));
  if(smoke)return;
  NetworkChange.NetworkAddressChanged+=OnAddress;
  SystemEvents.PowerModeChanged+=OnPower;
 }
 void OnAddress(object s,EventArgs e)=>netChanged=true;
 void OnPower(object s,PowerModeChangedEventArgs e){
  if(e.Mode==PowerModes.Resume)Dispatcher.InvokeAsync(()=>{if(!quitting){netChanged=true;DnsNetworkChanged();Log("从休眠恢复 · 重新验证当前线路");live?.ResetNetwork();ResetSites();ResetMainExit();CancelHealth();}});
 }
 void StopDesktop(){
  ResetMainExit();
  NetworkChange.NetworkAddressChanged-=OnAddress;SystemEvents.PowerModeChanged-=OnPower;mini?.Close();
 }
 string Scene=>pref.Ui.Networks.GetValueOrDefault(networkId,"standard");
 [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
 struct WindowBounds{public int Left,Top,Right,Bottom;}
 [System.Runtime.InteropServices.DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
 [System.Runtime.InteropServices.DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr hwnd,out WindowBounds rect);
 static bool Fullscreen(){
  var handle=GetForegroundWindow();
  if(handle==IntPtr.Zero||!GetWindowRect(handle,out var r))return false;
  var b=System.Windows.Forms.Screen.FromHandle(handle).Bounds;
  return r.Left==b.Left&&r.Top==b.Top&&r.Right==b.Right&&r.Bottom==b.Bottom;
 }
 // A Wi-Fi adapter and gateway address may be shared by many unrelated networks.
 static string ProfileKey(NetworkInterface adapter){
  var ip=adapter.GetIPProperties();
  string basis=adapter.Id+"|"+ip.GatewayAddresses.First().Address;
  if(adapter.NetworkInterfaceType==NetworkInterfaceType.Wireless80211){
   try{
    var type=Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"),true);
    dynamic manager=Activator.CreateInstance(type);
    var names=new List<string>();
    foreach(dynamic network in manager.GetNetworks(1))names.Add((string)network.GetName());
    if(names.Count>0)return NetworkHash(basis+"|"+JsonSerializer.Serialize(names.OrderBy(n=>n,StringComparer.Ordinal)));
   }catch(Exception ex)when(ex is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException or NotSupportedException or UnauthorizedAccessException){}
   // Without a profile, avoid persisting a Wi-Fi selection against an ambiguous gateway.
   return "";
  }
  return NetworkHash(basis);
 }
 internal static string NetworkHash(string basis)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(basis)));
 bool readingProfile;
 async Task RefreshProfile(){
  readingProfile=true;
  try{
   var (id,label)=await Task.Run(()=>{
    var n=NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(a=>a.OperationalStatus==OperationalStatus.Up&&a.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211&&a.GetIPProperties().GatewayAddresses.Any());
    return (n==null?"":ProfileKey(n),n?.Name??"未识别");
   });
   if(quitting||netChanged)return;
   networkLabel=label;
   if(id!=networkId||id==""){
    DnsNetworkChanged();live?.ResetNetwork();ResetSites();ResetMainExit();CancelHealth();networkId=id;
    Log("网络环境变化 · "+(Scene=="metered"?"节流模式":Scene=="pause"?"暂停网站轮询":"保持当前配置"));
   }
  }catch(Exception ex){
   if(!quitting){networkId="";networkLabel="无法识别";DnsNetworkChanged();Log("网络识别失败 · "+ErrorHint(ex));}
  }finally{readingProfile=false;}
 }
 void DesktopTick(){
  ExitTick();
  if(netChanged&&!readingProfile){netChanged=false;_=RefreshProfile();}
  string rate="↓ "+dRate+"   ↑ "+uRate;
   bool connected=live is {Dead:false}&&(owned||live.TunOn);
   string status=connected?"已连接":"未接管";
   tray.Text="HiProx · "+status+(pref.Ui.TrayRate?"  "+rate:"");
   UpdateMini(connected,status);
 }
 async Task<bool> DesktopCommand(string op,JsonElement m){
  if(op=="desktop"){
   var next=pref.Copy();
   var ui=m.GetProperty("ui").Deserialize<DesktopPrefs>()??throw new InvalidDataException();
   ui.Validate();next.Ui=ui;
   if(m.TryGetProperty("hours",out var h)){
    var arr=h.Deserialize<int[]>();
    if(arr.Length!=next.Sources.Count||arr.Any(x=>x<0||x>720))throw new InvalidDataException("更新周期应在 0 到 720 小时之间");
    for(int i=0;i<arr.Length;i++)next.Sources[i]=next.Sources[i] with{Hours=arr[i]};
   }
   if(m.TryGetProperty("scene",out var field)&&networkId!=""){
    if(field.GetString()=="standard")ui.Networks.Remove(networkId);
    else ui.Networks[networkId]=field.GetString();
   }
   CaptureSnapshot(pref,"偏好设置");Store.Save("settings.bin",next);pref=next;ResetSites();if(live!=null)live.Pref=pref;
   Log("偏好设置已保存");return true;
  }
  if(op=="exportReport"){
   var file=new SaveFileDialog{Title="导出 HiProx 网络诊断报告",FileName=$"HiProx-report-{DateTime.Now:yyyyMMdd-HHmmss}.txt",Filter="文本|*.txt"};
    if(file.ShowDialog(this)==true){File.WriteAllText(file.FileName,"HiProx "+typeof(Shell).Assembly.GetName().Version.ToString(2)+" · "+DateTime.Now+"\n"+toolsResult+"\n系统代理接管 "+owned+" · TUN "+(live?.TunOn==true));Log("诊断报告已保存到 "+file.FileName);}
   return true;
  }
  if(op!="toolCheck")return false;
  var result=new List<string>{"系统代理接管 "+owned+" · TUN "+(live?.TunOn==true)};
  string host=SiteProbe.Validate(m.GetProperty("host").GetString());
  using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(12));
  async Task Check(string name,Func<Task<string>> test){
   try{result.Add(name+"   "+await test());}catch(Exception e){result.Add(name+"   "+(e is OperationCanceledException?"超时":Shell.ErrorHint(e)));}
  }
  IPAddress[] ips=Array.Empty<IPAddress>();
  await Check("系统 DNS",async()=>{ips=await Dns.GetHostAddressesAsync(host,cts.Token);return string.Join(", ",ips.Take(6));});
  foreach(var family in new[]{AddressFamily.InterNetwork,AddressFamily.InterNetworkV6}){
   var ip=ips.FirstOrDefault(x=>x.AddressFamily==family);
   if(ip==null){result.Add(family+" · 无地址");continue;}
   await Check((family==AddressFamily.InterNetwork?"IPv4":"IPv6")+" TLS",async()=>{
    using var client=new TcpClient(family);var watch=Stopwatch.StartNew();
    await client.ConnectAsync(ip,443,cts.Token);
    using var ssl=new SslStream(client.GetStream());await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost=host},cts.Token);
    using var cert=new X509Certificate2(ssl.RemoteCertificate);
    return watch.ElapsedMilliseconds+" ms · "+ssl.SslProtocol+" · 有效至 "+cert.NotAfter.ToString("yyyy-MM-dd");
   });
  }
  if(live is {Dead:false})await Check("混合端口 / HTTP",async()=>{
   using var http=new HttpClient(new HttpClientHandler{Proxy=new WebProxy("http://127.0.0.1:"+live.Port),AllowAutoRedirect=false,UseCookies=false});
   var r=await SiteProbe.Read(http,host,cts.Token);return r.State+" "+r.Code+" · "+r.Ms+" ms";
  });
  toolsResult=host+"\n"+string.Join("\n",result);return true;
 }
}
