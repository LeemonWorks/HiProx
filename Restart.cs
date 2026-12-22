using System.IO.Pipes;
using Microsoft.Win32;
sealed record Restart(bool Proxy,bool Tun,bool Tray=false){
 internal IEnumerable<string> Arguments(){
  yield return "--updated";
  if(Proxy)yield return "--resume-proxy";
  if(Tun)yield return "--resume-tun";
  if(Tray)yield return "--tray";
 }
}
static class InstalledApp {
 internal const string Startup=@"Software\Microsoft\Windows\CurrentVersion\Run";
 internal static string Root=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));
 #if NET6_0
 internal static string Updater=>Path.Combine(Root,"Uninstall.exe");
 #else
 internal static string Updater=>Path.Combine(Root,"Update.exe");
 #endif
 internal static string Pipe=>"HiProx.Desktop."+Process.GetCurrentProcess().SessionId;
 internal static string UpgradePipe{
  get{
   using var process=Process.GetCurrentProcess();
   var hash=SHA256.HashData(Encoding.UTF8.GetBytes(Environment.ProcessPath.ToUpperInvariant()));
   return $"HiProx.Upgrade.{process.SessionId}.{Convert.ToHexString(hash)}";
  }
 }
 internal static bool Notify(){
  try{using var client=new NamedPipeClientStream(".",Pipe,PipeDirection.Out,PipeOptions.CurrentUserOnly);
   client.Connect(1200);client.WriteByte(1);return true;
  }catch(Exception e)when(e is TimeoutException or IOException or UnauthorizedAccessException){return false;}
 }
 internal static void Detach(){
  if(TunService.Installed)TunService.Manage(true).GetAwaiter().GetResult();
  using var run=Registry.CurrentUser.OpenSubKey(Startup,true);
  if(run?.GetValue("HiProx") is string item&&item.StartsWith("\""+Environment.ProcessPath+"\"",StringComparison.OrdinalIgnoreCase))
   run.DeleteValue("HiProx",false);
  using var key=Registry.CurrentUser.OpenSubKey(@"Software\LeemonWorks\HiProx",true);
  if(key?.GetValue("InstallPath") is string path&&Path.TrimEndingDirectorySeparator(path).Equals(Path.TrimEndingDirectorySeparator(Root),StringComparison.OrdinalIgnoreCase))
   key.DeleteValue("InstallPath",false);
 }
 internal static void Uninstall(bool purge){
  try{
   if(TunService.Installed)TunService.Manage(true).GetAwaiter().GetResult();
   if(purge){
    var data=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"HiProx","data");
     if(!string.Equals(data,Store.Root,StringComparison.OrdinalIgnoreCase)||!File.Exists(Path.Combine(data,".hiprox-data"))||
        (File.GetAttributes(data)&FileAttributes.ReparsePoint)!=0||
        (File.GetAttributes(Path.GetDirectoryName(data))&FileAttributes.ReparsePoint)!=0)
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
  }catch(Exception){AppNotice.Show("未完成卸载","请在 Windows 设置的应用列表中找到 HiProx，选择卸载。");}
 }
}
partial class Shell {
  internal bool SilentStart,RemoveRequested,RemoveData;
  internal Guid SetupReady;
  Restart CaptureRestart()=>new(owned,live is {TunOn:true,Dead:false},!IsVisible||WindowState==System.Windows.WindowState.Minimized);
  async Task ListenForUpgrade(){
   var ct=updateStop.Token;
   while(!ct.IsCancellationRequested){
    try{
     using var pipe=new NamedPipeServerStream(InstalledApp.UpgradePipe,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
      PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous);
     await pipe.WaitForConnectionAsync(ct);
     using var request=CancellationTokenSource.CreateLinkedTokenSource(ct);
     request.CancelAfter(TimeSpan.FromSeconds(3));
     var command=new byte[1];
     if(await pipe.ReadAsync(command.AsMemory(),request.Token)!=1||command[0] is not (1 or 2)||quitting)continue;
     if(busy||downloading||(!ready&&SetupReady==Guid.Empty)){pipe.WriteByte(1);continue;}
     var state=CaptureRestart();
     if(state.Tun&&live?.ServiceTun!=true&&command[0]!=2){pipe.WriteByte(2);continue;}
     // High bit marks a state offer; the low bits carry proxy, TUN and tray.
     pipe.WriteByte((byte)(0x80|(state.Proxy?1:0)|(state.Tun?2:0)|(state.Tray?4:0)));
     if(await pipe.ReadAsync(command.AsMemory(),request.Token)!=1||command[0]!=3||quitting)continue;
     if(busy||downloading||state!=CaptureRestart()){pipe.WriteByte(1);continue;}
     pipe.WriteByte(3);
     try{Quit();}
     catch(Exception ex){
      Debug.WriteLine(ex);
      Environment.ExitCode=1;
      System.Windows.Application.Current.Shutdown(1);
     }
     return;
    }catch(OperationCanceledException)when(ct.IsCancellationRequested){return;}
    catch(OperationCanceledException){}
    catch(IOException){if(!ct.IsCancellationRequested)await Task.Delay(200);}
    catch(UnauthorizedAccessException){return;}
   }
  }
   async void SignalSetupReady(){
    if(SetupReady==Guid.Empty)return;
    var resume=Resume;
    var token=updateStop.Token;
    try{
     // The caller schedules initial engine startup in the same WebView event.
     await Task.Yield();
     while(busy)await Task.Delay(100,token);
     if(quitting)return;
     if(pref.Sources.Count>0&&live is not {Dead:false}||
        resume?.Tun==true&&live is not {Dead:false,TunOn:true}||
        resume?.Proxy==true&&(live is not {Dead:false}||!ProxyState.Own(live.Port))){
      Environment.ExitCode=1;
      Quit();
      return;
     }
     if(EventWaitHandle.TryOpenExisting("HiProx.Started."+SetupReady.ToString("N"),out var signal)){
      using(signal)signal.Set();
     }
    }catch(OperationCanceledException)when(token.IsCancellationRequested){}
    catch(Exception ex){Debug.WriteLine(ex);}
   }
 async Task ListenUpdates(){
  var ct=updateStop.Token;
  try{
   while(!quitting){
    using var pipe=new NamedPipeServerStream(InstalledApp.Pipe,PipeDirection.In,1,PipeTransmissionMode.Byte,PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous);
    await pipe.WaitForConnectionAsync(ct);
    if(!quitting)Open();
   }
  }catch(OperationCanceledException)when(ct.IsCancellationRequested){}
  catch(Exception e){if(!quitting)Log("请从托盘打开窗口 · "+Shell.ErrorHint(e));}
 }
}
