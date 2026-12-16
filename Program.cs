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
  if(!first){if(!smoke&&!InstalledApp.Notify())AppNotice.Show("HiProx 已在运行","请从系统托盘打开。");return;}
  Shell shell=null;
  try{
   var app=new System.Windows.Application();
   shell=new Shell(smoke){SilentStart=args.Contains("--tray")};
#if QA_BUILD
   if(smoke&&args.Contains("--power-test")){
    shell.Left=-30000;shell.Top=-30000;shell.ShowActivated=false;shell.ShowInTaskbar=false;shell.Opacity=0;
   }
#endif
   if(!smoke&&args.Contains("--updated"))
    shell.Resume=new(args.Contains("--resume-proxy"),args.Contains("--resume-tun")&&Engine.Admin());
   app.SessionEnding+=(_,_)=>shell.Quit();
   app.Run(shell);
  }catch(Exception ex){
   if(smoke){Directory.CreateDirectory(Store.Root);File.WriteAllText(Store.FileOf("ui.txt"),ex.ToString());Environment.ExitCode=1;}
   else AppNotice.Show("启动失败","请检查用户数据目录是否可写。\n"+ex.GetType().Name);
  }finally{if(!smoke)ProxyState.Restore();}
  if(shell?.RemoveRequested==true)InstalledApp.Uninstall(shell.RemoveData);
 }
}
