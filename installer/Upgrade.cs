using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

static partial class Setup {
 const string AppMutex="LeemonProxy.Leemon.1";
 const string ModernUninstallKey=@"Software\Microsoft\Windows\CurrentVersion\Uninstall\HiProx";
 const string ManualExit="无法安全请求 HiProx 退出。旧版 4.2 请在当前用户的系统托盘选择「退出并恢复代理」，再点击重试。若在其他会话运行，请在那里退出。";
 static readonly Version TargetVersion=typeof(Setup).Assembly.GetName().Version;
 static bool SamePath(string a,string b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
 static Version ParseVersion(string text){
  if(!Version.TryParse(text,out var v)||v.Build<0)throw new InvalidDataException("无法确认 HiProx 版本。");
  return new Version(v.Major,v.Minor,v.Build,Math.Max(0,v.Revision));
 }
 static Version ManifestVersion(string path){
  var info=new FileInfo(path);
  if(info.Length>1024*1024)throw new InvalidDataException("HiProx 安装清单无效。");
  var metadata=XDocument.Load(path).Root.Elements().Single(x=>x.Name.LocalName=="metadata");
  string Read(string name)=>metadata.Elements().SingleOrDefault(x=>x.Name.LocalName==name)?.Value;
  if(Read("id")!="HiProx"||!SamePath(Read("mainExe"),"HiProx.exe"))
   throw new InvalidDataException("HiProx 安装清单标识不匹配。");
  return ParseVersion(Read("version"));
 }
 static Version InstalledVersion(string path){
  var current=new DirectoryInfo(Path.Combine(path,"current"));
  if(HasLink(current))throw new IOException("原安装目录包含文件或目录链接。");
  var launcher=Path.Combine(path,Legacy?"Uninstall.exe":"Update.exe");
  if((File.GetAttributes(launcher)&FileAttributes.ReparsePoint)!=0)throw new IOException("安装组件不能是链接。");
  Version recorded;
  if(Legacy){
   using var hive=RegistryKey.OpenBaseKey(RegistryHive.CurrentUser,RegistryView.Registry32);
   using var key=hive.OpenSubKey(OldKey);
   recorded=ParseVersion(key?.GetValue("DisplayVersion") as string);
  }else recorded=ManifestVersion(Path.Combine(current.FullName,"sq.version"));
  var exe=AppFile(path);
  // A damaged or missing executable is repairable if installation metadata is intact.
  if(File.Exists(exe)&&Version.TryParse(FileVersionInfo.GetVersionInfo(exe).FileVersion,out var binary)&&binary.Build>=0){
   binary=new Version(binary.Major,binary.Minor,binary.Build,Math.Max(0,binary.Revision));
   if(binary>recorded)return binary;
  }
  return recorded;
 }
 static void PreventDowngrade(Version installed){
  if(installed>TargetVersion)throw new IOException("本机已有更新版本，已阻止降级。");
 }
  static void StageModern(string stage,string package,CancellationToken token){
  using var zip=ZipFile.OpenRead(package);
  const string prefix="lib/app/";
  var entries=zip.Entries.Where(e=>e.FullName.StartsWith(prefix,StringComparison.Ordinal)&&e.Name!="").ToArray();
  var manifest=zip.Entries.Single(e=>e.FullName.EndsWith(".nuspec",StringComparison.OrdinalIgnoreCase)&&!e.FullName.Contains('/'));
  if(new DriveInfo(Path.GetPathRoot(stage)).AvailableFreeSpace<entries.Sum(e=>e.Length)+manifest.Length)
   throw new IOException("安装磁盘空间不足，无法准备升级文件。");
  Directory.CreateDirectory(stage);
  foreach(var entry in entries){
   token.ThrowIfCancellationRequested();
   var name=entry.FullName.Substring(prefix.Length);
   if(name.EndsWith("_ExecutionStub.exe",StringComparison.OrdinalIgnoreCase)||SamePath(name,"Squirrel.exe"))continue;
   if(name.Contains('\\')||name.EndsWith(".__symlink",StringComparison.OrdinalIgnoreCase)||
      ((entry.ExternalAttributes>>16)&0xF000)==0xA000||
       name.Split('/').Any(s=>s.Length==0||s.IndexOfAny(InvalidNameChars)>=0||s.EndsWith(".")||s.EndsWith(" ")||
        IsDeviceName(s)))
    throw new InvalidDataException("更新包包含无效文件路径。");
   var target=Path.Combine(stage,name);
   Directory.CreateDirectory(Path.GetDirectoryName(target));
   entry.ExtractToFile(target);
  }
   var version=Path.Combine(stage,"sq.version");
  if(!File.Exists(version))manifest.ExtractToFile(version);
  if(ManifestVersion(version)!=TargetVersion)throw new InvalidDataException("更新包清单版本不匹配。");
 }
  static bool IsDeviceName(string segment){
   var stem=segment.Split('.')[0].TrimEnd().ToUpperInvariant();
   return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"||
    stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))&&
     stem[3] is (>= '0' and <= '9') or '¹' or '²' or '³';
  }
 static void ValidateStaged(string current){
  foreach(var name in new[]{"HiProx.exe","mihomo.exe","HiProxService.exe","Country.mmdb"})
   if(new FileInfo(Path.Combine(current,name)).Length==0)throw new InvalidDataException("更新包缺少有效文件："+name);
  if(ParseVersion(FileVersionInfo.GetVersionInfo(Path.Combine(current,"HiProx.exe")).FileVersion)!=TargetVersion)
   throw new InvalidDataException("更新包程序版本不匹配。");
 }
 static FileStream LockUpgrade(string path){
  // The standard install shares Velopack's exclusive Windows package lock.
  var dir=Legacy?path:Path.Combine(path,"packages");
  Directory.CreateDirectory(dir);
  var file=Path.Combine(dir,Legacy?".hiprox-upgrade-lock":".velopack_lock");
  if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0||
     (File.Exists(file)&&(File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0))
   throw new IOException("安装锁所在位置不能是链接。");
  return new FileStream(file,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,4096,
   Legacy?FileOptions.DeleteOnClose:FileOptions.None);
 }
 static RegistryKey OpenUpgradeRegistration(string path){
  using var hive=RegistryKey.OpenBaseKey(RegistryHive.CurrentUser,Legacy?RegistryView.Registry32:RegistryView.Registry64);
  var key=hive.OpenSubKey(Legacy?OldKey:ModernUninstallKey,true);
  if(key==null){
   if(Legacy)throw new IOException("未找到兼容版安装登记。");
   return null;
  }
  try{
   if(key.GetValue("InstallLocation") is string value){
    if(value.StartsWith(@"\\?\",StringComparison.Ordinal))value=value.Substring(4);
    if(IsLocalAbsolute(value)&&SamePath(path,NormalizeDirectory(value)))return key;
   }
   if(Legacy)throw new IOException("兼容版安装登记与选定目录不匹配。");
  }catch{key.Dispose();throw;}
  key.Dispose();
  return null;
 }
 [DllImport("kernel32.dll",SetLastError=true)]
 static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint id);
 static async Task<int> RequestExit(string exe,Process target){
  var hash=SHA256.HashData(Encoding.UTF8.GetBytes(exe.ToUpperInvariant()));
  using var pipe=new NamedPipeClientStream(".", $"HiProx.Upgrade.{target.SessionId}.{Convert.ToHexString(hash)}",
   PipeDirection.InOut,PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous);
  using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(4));
  using var identity=WindowsIdentity.GetCurrent();
  bool admin=new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
  try{
   await pipe.ConnectAsync(1500,deadline.Token);
   if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out var pid)||pid!=target.Id||target.HasExited)
    throw new IOException(ManualExit);
   // Get a state offer before committing exit; the client rejects a changed snapshot.
   var response=new byte[]{(byte)(admin?2:1)};
   await pipe.WriteAsync(response.AsMemory(),deadline.Token);
   if(await pipe.ReadAsync(response.AsMemory(),deadline.Token)!=1)return -1;
   int state=response[0];
   if(state<0x80||state>0x87)return state;
   response[0]=3;
   await pipe.WriteAsync(response.AsMemory(),deadline.Token);
   if(await pipe.ReadAsync(response.AsMemory(),deadline.Token)!=1)return -1;
   return response[0]==3?state:response[0];
  }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or TimeoutException or OperationCanceledException){
   throw new IOException(ManualExit+" 若客户端以管理员身份运行，请用同一 Windows 用户的管理员权限打开向导。",ex);
  }
 }
 static async Task<int> StopClient(string exe,CancellationToken token){
  using var self=Process.GetCurrentProcess();
  var candidates=Process.GetProcessesByName("HiProx");
  try{
   Process match=null;
   foreach(var target in candidates){
    token.ThrowIfCancellationRequested();
    string image;
    try{image=target.MainModule?.FileName;}
    catch(Exception ex)when(ex is Win32Exception or InvalidOperationException){
     if(target.HasExited)continue;
     throw new IOException(ManualExit,ex);
    }
    if(target.HasExited)continue;
    if(!SamePath(exe,image)){
     if(target.SessionId==self.SessionId)
      throw new IOException("当前会话正在运行另一安装路径的 HiProx。请从其托盘退出后重试。");
     continue;
    }
    if(target.SessionId!=self.SessionId||match!=null)throw new IOException(ManualExit);
    match=target;
   }
   if(match==null||match.HasExited)return 0;
   token.ThrowIfCancellationRequested();
   return await StopVerifiedClient(exe,match);
  }finally{foreach(var candidate in candidates)candidate.Dispose();}
 }
 static async Task<int> StopVerifiedClient(string exe,Process target){
  var v=FileVersionInfo.GetVersionInfo(exe);
  int state=v.FileMajorPart==4&&v.FileMinorPart==2?await Task.Run(()=>StopOldClient(target)):await RequestExit(exe,target);
  if(state==1)throw new IOException("HiProx 正在处理其他操作，请等待完成后重试。");
  if(state==2)throw new IOException("HiProx 的 TUN 正在运行。请用同一 Windows 用户的管理员权限打开安装向导，以便恢复 TUN。");
  if(state<0x80||state>0x87)throw new IOException(ManualExit);
  try{await target.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(25));}
  catch(TimeoutException ex){throw new IOException("HiProx 尚未正常退出，请等待退出。",ex);}
  if(target.ExitCode!=0)throw new IOException("HiProx 未确认正常退出。请重新启动客户端检查连接。");
  return state;
 }
 static Process StartClient(string exe,int state,Guid ready=default){
  var start=new ProcessStartInfo(exe){WorkingDirectory=Path.GetDirectoryName(exe),UseShellExecute=false};
  if(state!=0){
   start.ArgumentList.Add("--updated");
   if((state&1)!=0)start.ArgumentList.Add("--resume-proxy");
   if((state&2)!=0)start.ArgumentList.Add("--resume-tun");
   if((state&4)!=0)start.ArgumentList.Add("--tray");
  }
  if(ready!=Guid.Empty){
   start.ArgumentList.Add("--setup-ready");
   start.ArgumentList.Add(ready.ToString("N"));
  }
  return Process.Start(start)??throw new IOException("无法启动 HiProx。");
 }
 static async Task WaitForStartup(Process app,EventWaitHandle ready){
  var watch=Stopwatch.StartNew();
   while(watch.Elapsed<TimeSpan.FromSeconds(90)){
   if(app.HasExited)throw new IOException("新版本启动失败，错误码 "+app.ExitCode+"。");
   if(ready.WaitOne(0))return;
   await Task.Delay(200);
  }
  throw new IOException("新版本未在限时内就绪。");
 }
 sealed class UpgradeFiles {
  readonly string current,stage,backup;
  bool movedOld,movedNew;
  internal UpgradeFiles(string path,string work){
   current=Path.Combine(path,"current");
   stage=Path.Combine(work,"new");
   backup=Path.Combine(work,"previous");
  }
  internal string Stage=>stage;
  internal bool Replaced=>movedNew;
  internal void Apply(){
   Directory.Move(current,backup);
   movedOld=true;
   Directory.Move(stage,current);
   movedNew=true;
  }
  internal void Rollback(){
   if(movedNew)Directory.Move(current,stage);
   if(movedOld)Directory.Move(backup,current);
  }
 }
 static async Task Upgrade(string path,string package,IProgress<string> progress,CancellationToken token,bool silent=false){
  using var installLock=LockUpgrade(path);
  var work=CreatePrivateDirectory(path,".hiprox-upgrade-");
  var files=new UpgradeFiles(path,work);
  var exe=AppFile(path);
  var uninstall=Path.Combine(path,"Uninstall.exe");
  var stagedUninstall=Path.Combine(work,"Uninstall.exe");
  var oldUninstall=Path.Combine(work,"previous-uninstall.exe");
  bool uninstallReplaced=false,keepBackup=false;
  int state=0;
  Mutex guard=null;
  RegistryKey registration=null;
  object oldVersion=null;
  bool versionWritten=false;
  Process newClient=null;
  try{
   PreventDowngrade(InstalledVersion(path));
   progress.Report("正在准备并校验新版本文件…");
   await Task.Run(()=>{
    if(Legacy){
     StageLegacy(files.Stage,package,token);
     File.Copy(Path.Combine(AppContext.BaseDirectory,"Uninstall.exe"),stagedUninstall);
    }else StageModern(files.Stage,package,token);
    ValidateStaged(files.Stage);
    // A same-volume move retains the private staging ACL. A separate UAC
    // administrator must be able to read the binaries to install the TUN service.
    var program=new DirectoryInfo(files.Stage);
    var access=program.GetAccessControl(AccessControlSections.Access);
    access.AddAccessRule(new FileSystemAccessRule(
     new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null),
     FileSystemRights.ReadAndExecute,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,
     PropagationFlags.None,AccessControlType.Allow));
    program.SetAccessControl(access);
   },token);
   registration=OpenUpgradeRegistration(path);
   oldVersion=registration?.GetValue("DisplayVersion");
   token.ThrowIfCancellationRequested();
   if(Validate(path,path)!="")throw new IOException("安装目录已变化，请重新打开向导。");
   PreventDowngrade(InstalledVersion(path));
   if(!silent){
    // Keeping a handle to the existing mutex also prevents a new client from starting after handoff.
    guard=new Mutex(false,AppMutex);
    progress.Report("正在检查运行中的 HiProx…");
    state=await StopClient(exe,token);
   }
   token.ThrowIfCancellationRequested();
   PreventDowngrade(InstalledVersion(path));
   progress.Report("正在替换程序文件，保留个人设置…");
   files.Apply();
   if(Legacy){
    File.Replace(stagedUninstall,uninstall,oldUninstall);
    uninstallReplaced=true;
   }
   if(registration!=null){
    registration.SetValue("DisplayVersion",TargetVersion.ToString(3));
    versionWritten=true;
   }
   ValidateStaged(Path.Combine(path,"current"));
   if(silent)return;
   progress.Report("正在重新打开 HiProx 并恢复连接状态…");
   var id=Guid.NewGuid();
   using var ready=new EventWaitHandle(false,EventResetMode.AutoReset,"HiProx.Started."+id.ToString("N"));
   guard.Dispose();guard=null;
   newClient=StartClient(exe,state,id);
   await WaitForStartup(newClient,ready);
  }catch(Exception error){
   progress.Report("正在恢复原安装…");
   try{
    if(guard==null&&(newClient!=null||files.Replaced))guard=new Mutex(false,AppMutex);
    if(newClient!=null&&!newClient.HasExited)await StopVerifiedClient(exe,newClient);
    files.Rollback();
    if(uninstallReplaced)File.Replace(oldUninstall,uninstall,null);
    if(versionWritten){
     if(oldVersion==null)registration.DeleteValue("DisplayVersion",false);
     else registration.SetValue("DisplayVersion",oldVersion);
    }
   }catch(Exception recovery){
    keepBackup=true;
    throw new IOException(error.Message+"\n无法完整回滚："+recovery.Message+"\n恢复文件保存在："+work,recovery);
   }finally{guard?.Dispose();guard=null;}
   if(state!=0){
    try{using var restored=StartClient(exe,state);}
    catch(Exception restart){throw new IOException(error.Message+"\n原安装已恢复，但未能重新启动："+restart.Message,restart);}
   }
   throw;
  }finally{
   guard?.Dispose();
   newClient?.Dispose();
   registration?.Dispose();
   if(!keepBackup)DeleteWork(work);
  }
 }
 static void DeleteWork(string path){
  try{Directory.Delete(path,true);}
  catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){Debug.WriteLine(ex);}
 }
}

