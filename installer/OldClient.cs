using System;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Linq;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

static partial class Setup {
 [StructLayout(LayoutKind.Sequential)]
 struct OldClient {public int Pid; public System.Runtime.InteropServices.ComTypes.FILETIME Started;}
 [DllImport("rstrtmgr.dll",CharSet=CharSet.Unicode)]
 static extern int RmStartSession(out uint session,uint flags,StringBuilder key);
 [DllImport("rstrtmgr.dll",CharSet=CharSet.Unicode)]
 static extern int RmRegisterResources(uint session,uint files,IntPtr filenames,uint count,OldClient[] clients,uint services,IntPtr names);
 [DllImport("rstrtmgr.dll")]static extern int RmShutdown(uint session,uint flags,IntPtr callback);
 [DllImport("rstrtmgr.dll")]static extern int RmEndSession(uint session);
 [DllImport("advapi32.dll",SetLastError=true)]static extern bool OpenProcessToken(IntPtr process,uint access,out SafeAccessTokenHandle token);

 static bool OldProxyOwned(){
  string file=Path.Combine(Local,"HiProx","data","restore.bin");
  if(!File.Exists(file))return false;
  var data=ProtectedData.Unprotect(File.ReadAllBytes(file),null,DataProtectionScope.CurrentUser);
  using var state=JsonDocument.Parse(data);
  using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
  return Equals(key?.GetValue("ProxyEnable"),1)&&state.RootElement.TryGetProperty("Our",out var ours)
   &&ours.GetString() is string server&&server.StartsWith("127.0.0.1:",StringComparison.Ordinal)&&Equals(key.GetValue("ProxyServer"),server);
 }
 // 4.2 has no upgrade pipe. Register only this exact process, never a file,
 // service or wildcard. Do not request forced shutdown.
 static int StopOldClient(Process target){
  if(!OpenProcessToken(target.Handle,8,out var token))throw new IOException(ManualExit);
  using var self=WindowsIdentity.GetCurrent();
  using(token)using(var other=new WindowsIdentity(token.DangerousGetHandle())){
   if(self.User==null||!self.User.Equals(other.User))throw new IOException(ManualExit);
  }
  bool tun=NetworkInterface.GetAllNetworkInterfaces().Any(n=>(n.Name is "HiProx TUN" or "ProxyHelmTun")&&n.OperationalStatus==OperationalStatus.Up);
  if(tun&&!new WindowsPrincipal(self).IsInRole(WindowsBuiltInRole.Administrator))return 2;
  int state=0x80|(OldProxyOwned()?1:0)|(tun?2:0)|(target.MainWindowHandle==IntPtr.Zero?4:0);
  long start=target.StartTime.ToFileTimeUtc();
  var process=new OldClient{Pid=target.Id,Started=new(){dwLowDateTime=(int)start,dwHighDateTime=(int)(start>>32)}};
  if(RmStartSession(out var session,0,new StringBuilder(33))!=0)throw new IOException(ManualExit);
  try{
   if(RmRegisterResources(session,0,IntPtr.Zero,1,new[]{process},0,IntPtr.Zero)!=0)throw new IOException(ManualExit);
   if(RmShutdown(session,0,IntPtr.Zero)!=0&&!target.HasExited)throw new IOException(ManualExit);
   return state;
  }finally{RmEndSession(session);}
 }
}
