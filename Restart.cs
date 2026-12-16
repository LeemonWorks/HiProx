using System.IO.Pipes;
using Microsoft.Win32;
sealed record Restart(bool Proxy,bool Tun);
static class InstalledApp {
 internal const string Startup=@"Software\Microsoft\Windows\CurrentVersion\Run";
 internal static string Root=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));
 #if NET6_0
 internal static string Updater=>Path.Combine(Root,"Uninstall.exe");
 #else
 internal static string Updater=>Path.Combine(Root,"Update.exe");
 #endif
 internal static string Pipe=>"HiProx.Desktop."+Process.GetCurrentProcess().SessionId;
 internal static bool Notify(){
  try{using var client=new NamedPipeClientStream(".",Pipe,PipeDirection.Out,PipeOptions.CurrentUserOnly);
   client.Connect(1200);client.WriteByte(1);return true;
  }catch(Exception e)when(e is TimeoutException or IOException or UnauthorizedAccessException){return false;}
 }
 internal static void Detach(){
  using var run=Registry.CurrentUser.OpenSubKey(Startup,true);
  if(run?.GetValue("HiProx") is string item&&item.StartsWith("\""+Environment.ProcessPath+"\"",StringComparison.OrdinalIgnoreCase))
   run.DeleteValue("HiProx",false);
  using var key=Registry.CurrentUser.OpenSubKey(@"Software\LeemonWorks\HiProx",true);
  if(key?.GetValue("InstallPath") is string path&&Path.TrimEndingDirectorySeparator(path).Equals(Path.TrimEndingDirectorySeparator(Root),StringComparison.OrdinalIgnoreCase))
   key.DeleteValue("InstallPath",false);
 }
 internal static void Uninstall(bool purge){
  try{
   if(purge){
    var data=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"HiProx","data");
    if(!string.Equals(data,Store.Root,StringComparison.OrdinalIgnoreCase)||new DirectoryInfo(data).LinkTarget!=null||
       Directory.GetParent(data).LinkTarget!=null||!File.Exists(Path.Combine(data,".hiprox-data")))
     throw new InvalidDataException("无法确认数据目录，未清除。");
    // The user explicitly selected removal. WebView2 may need a moment to release its cache.
    for(int attempt=0;;attempt++){
     try{Directory.Delete(data,true);break;}
     catch(IOException)when(attempt<8){Thread.Sleep(400);}
    }
   }
   #if NET6_0
   using var process=Process.Start(new ProcessStartInfo(Updater){UseShellExecute=false,ArgumentList={"/S"}});
   #else
   using var process=Process.Start(new ProcessStartInfo(Updater){UseShellExecute=false,ArgumentList={"uninstall","--silent"}});
   #endif
  }catch(Exception e){AppNotice.Show("未完成卸载","请在 Windows 已安装的应用中卸载。"+e.GetType().Name);}
 }
}
partial class Shell {
 internal bool SilentStart,RemoveRequested,RemoveData;
 async Task ListenUpdates(){
  var ct=updateStop.Token;
  try{
   while(!quitting){
    using var pipe=new NamedPipeServerStream(InstalledApp.Pipe,PipeDirection.In,1,PipeTransmissionMode.Byte,PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous);
    await pipe.WaitForConnectionAsync(ct);
    if(!quitting)Open();
   }
  }catch(OperationCanceledException)when(ct.IsCancellationRequested){}
  catch(Exception e){if(!quitting)Log("请从托盘打开窗口 · "+e.GetType().Name);}
 }
}
