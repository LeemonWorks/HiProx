using Velopack;
class Program {
 [STAThread] static void Main(string[] args){
  #if QA_BUILD
  if(args.Contains("--test")){Smoke.Run("--test").GetAwaiter().GetResult();return;}
  bool smoke=args.Contains("--ui-test");
  #else
  bool smoke=false;
  #endif
  if(smoke)Store.Root=Path.Combine(AppContext.BaseDirectory,"ui-checks");
  else{
   #if !NET6_0
   VelopackApp.Build().SetAutoApplyOnStartup(false)
    .OnBeforeUninstallFastCallback(_=>InstalledApp.Detach()).Run();

   #endif
   }
   using var mutex=new Mutex(true,smoke?"LeemonProxy.UI.Check":"LeemonProxy.Leemon.1",out var first);
   if(!first){
    if(args.Contains("--setup-ready"))Environment.ExitCode=1;
    else if(!smoke&&!InstalledApp.Notify())AppNotice.Show("HiProx 已在运行","请从系统托盘打开。");
    return;
   }
  Shell shell=null;
  bool retry=false;
  try{
   var app=new System.Windows.Application();
   shell=new Shell(smoke){SilentStart=args.Contains("--tray")};
   if(shell.SilentStart){shell.ShowActivated=false;shell.ShowInTaskbar=false;shell.Opacity=0;}
   int setupArg=Array.IndexOf(args,"--setup-ready");
   if(!smoke&&setupArg>=0&&setupArg+1<args.Length&&Guid.TryParseExact(args[setupArg+1],"N",out var setupReady))
    shell.SetupReady=setupReady;
#if QA_BUILD
   if(smoke&&args.Contains("--power-test")){
    shell.Left=-30000;shell.Top=-30000;shell.ShowActivated=false;shell.ShowInTaskbar=false;shell.Opacity=0;
   }
#endif
   if(!smoke&&args.Contains("--updated"))
    shell.Resume=new(args.Contains("--resume-proxy"),args.Contains("--resume-tun"),shell.SilentStart);
   app.SessionEnding+=(_,_)=>shell.Quit();
   app.Run(shell);
  }catch(Exception ex){
   if(smoke){Directory.CreateDirectory(Store.Root);File.WriteAllText(Store.FileOf("ui.txt"),ex.ToString());Environment.ExitCode=1;}
    else if(args.Contains("--setup-ready"))Environment.ExitCode=1;
    else retry=AppNotice.Show("启动失败",Shell.ErrorHint(ex)+"\n检查数据目录权限并关闭其他实例后，可重新启动。",allowRetry:true);
  }finally{if(!smoke)ProxyState.Restore();}
  if(retry||shell?.RetryRequested==true){
   mutex.ReleaseMutex();mutex.Dispose();
   try{using var child=Process.Start(new ProcessStartInfo(Environment.ProcessPath){UseShellExecute=false});}
   catch(Exception error){AppNotice.Show("无法重新启动",Shell.ErrorHint(error));}
   return;
  }
  if(shell?.RemoveRequested==true)InstalledApp.Uninstall(shell.RemoveData);
 }
}
