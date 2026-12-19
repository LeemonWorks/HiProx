using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

static partial class Setup {
 const string RegistryPath=@"Software\LeemonWorks\HiProx";
 const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
 static readonly string Local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
 static readonly char[] InvalidNameChars=Path.GetInvalidFileNameChars();
 internal static readonly string DefaultPath=Path.Combine(Local,"Programs",Legacy?"HiProx7":"HiProx");
 static string Registered(){
  if(Legacy)return LegacyRoot();
  using var key=Registry.CurrentUser.OpenSubKey(RegistryPath);
  var installed=key?.GetValue("InstallPath") as string;
   if(installed!=null&&IsLocalAbsolute(installed)&&Directory.Exists(installed))return installed;
   return Directory.Exists(Path.Combine(DefaultPath,"current"))?DefaultPath:null;
 }
 static string AppFile(string root)=>Path.Combine(root,"current","HiProx.exe");
 static Stream Resource(string name)=>typeof(Setup).Assembly.GetManifestResourceStream(name)??throw new InvalidDataException("安装包缺少必要资源。");
 static bool IsLocalAbsolute(string path)=>path.Length>=3&&
  ((path[0]>='A'&&path[0]<='Z')||(path[0]>='a'&&path[0]<='z'))&&
  path[1]==':'&&(path[2]=='\\'||path[2]=='/');
  internal static string NormalizeDirectory(string path){
  var full=Path.GetFullPath(path.Replace('/','\\'));
  return full==Path.GetPathRoot(full)?full:full.TrimEnd('\\');
 }
 internal static string Validate(string path,string existing){
  try{
   if(string.IsNullOrWhiteSpace(path)||!IsLocalAbsolute(path)||path.Length>170||
      path.Skip(2).Any(c=>InvalidNameChars.Contains(c)&&c!='\\'&&c!='/'))
    return "请选择本地磁盘上的有效文件夹，路径不超过 170 个字符。";
   var dir=NormalizeDirectory(path);
   var root=Path.GetPathRoot(dir);
   if(dir==root||path.Substring(3).Split('\\','/').Any(s=>s!="."&&s!=".."&&
      (s.EndsWith(".",StringComparison.Ordinal)||s.EndsWith(" ",StringComparison.Ordinal))))
    return "请选择专用的安装文件夹，不能使用磁盘根目录。";
   var data=Path.Combine(Local,"HiProx");
   if((dir+"\\").StartsWith(data+"\\",StringComparison.OrdinalIgnoreCase)||(data+"\\").StartsWith(dir+"\\",StringComparison.OrdinalIgnoreCase))
    return "安装目录与个人数据目录必须分开。";
   var drive=new DriveInfo(root);
   if(!drive.IsReady||drive.DriveType!=DriveType.Fixed)return "请选择本机可用的固定磁盘。";
   if(drive.AvailableFreeSpace<600L*1024*1024)return "安装磁盘至少需要 600 MB 可用空间。";
   for(var cur=new DirectoryInfo(dir);cur!=null;cur=cur.Parent){
    FileAttributes attributes;
    try{attributes=File.GetAttributes(cur.FullName);}
    catch(FileNotFoundException){continue;}
    catch(DirectoryNotFoundException){continue;}
    if((attributes&FileAttributes.ReparsePoint)!=0)return "请选择实际文件夹，不能使用目录链接。";
    if((attributes&FileAttributes.Directory)==0)return "请选择专用的安装文件夹，不能使用磁盘根目录。";
   }
   if(existing!=null){
    if(!string.Equals(dir,NormalizeDirectory(existing),StringComparison.OrdinalIgnoreCase)
       ||!Directory.Exists(Path.Combine(dir,"current"))||!File.Exists(Path.Combine(dir,Legacy?"Uninstall.exe":"Update.exe"))
      ||(!Legacy&&!File.Exists(Path.Combine(dir,"current","sq.version"))))
     return "未找到完整安装，请检查原安装目录。";
   }else if(Directory.Exists(dir)&&Directory.EnumerateFileSystemEntries(dir).Any())return "目录不为空，请另选空文件夹。旧版配置可在安装后导入。";
   return "";
  }catch(Exception ex)when(ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException){return "目录不可访问，请换一个文件夹。";}
 }
 static void Probe(string path){
  var folder=new DirectoryInfo(path);
  while(!folder.Exists)folder=folder.Parent??throw new IOException("安装位置不存在。");
  using var test=new FileStream(Path.Combine(folder.FullName,".hiprox-"+Guid.NewGuid().ToString("N")),FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
 }
 [DataContract]
 sealed class ReleaseFeed {
  [DataMember(IsRequired=true)] public ReleaseAsset[] Assets {get;set;}
 }
 [DataContract]
 sealed class ReleaseAsset {
  [DataMember] public string Type {get;set;}
  [DataMember] public string PackageId {get;set;}
  [DataMember] public string Version {get;set;}
  [DataMember] public long Size {get;set;}
  [DataMember] public string SHA256 {get;set;}
 }
 static void Extract(string output,bool upgrade){
  using var stream=Resource("payload");
  using var manifest=Resource("feed");
  var feed=(ReleaseFeed)new DataContractJsonSerializer(typeof(ReleaseFeed)).ReadObject(manifest);
  var asset=feed.Assets.Single(x=>x.Type=="Full"&&x.PackageId=="HiProx"&&x.Version==typeof(Setup).Assembly.GetName().Version.ToString(3));
   if(asset.Size<=0||asset.Size>stream.Length)throw new InvalidDataException("安装包内的升级文件大小无效。");
   if(new DriveInfo(Path.GetPathRoot(output)).AvailableFreeSpace<(upgrade?asset.Size:stream.Length))
    throw new IOException("解包磁盘空间不足。");
  var checksum=upgrade?asset.SHA256:typeof(Setup).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a=>a.Key=="PayloadHash").Value;
   if(upgrade)stream.Seek(-asset.Size,SeekOrigin.End);
  const int bufferSize=128*1024;
  using var target=new FileStream(output,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,bufferSize);
  stream.CopyTo(target,bufferSize);
  target.Position=0;
   using var sha256=SHA256.Create();
   if(!string.Equals(Convert.ToHexString(sha256.ComputeHash(target)),checksum,StringComparison.OrdinalIgnoreCase))
   throw new InvalidDataException("安装文件校验失败，请重新下载。");
 }
 [StructLayout(LayoutKind.Sequential)]
 struct SecurityAttributes {
  public int Length;
  public IntPtr Descriptor;
  [MarshalAs(UnmanagedType.Bool)] public bool InheritHandle;
 }
 [DllImport("kernel32.dll",EntryPoint="CreateDirectoryW",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
 [return: MarshalAs(UnmanagedType.Bool)]
 static extern bool CreateDirectory(string path,ref SecurityAttributes attributes);
  static string CreatePrivateTemp(string prefix){
   if(!IsLocalAbsolute(Local))throw new IOException("无法定位用户临时目录。");
   return CreatePrivateDirectory(Local,prefix);
  }
  static string CreatePrivateDirectory(string parent,string prefix){
   // Apply the ACL at creation, without opening an existing directory.
  using var identity=WindowsIdentity.GetCurrent();
  var security=new DirectorySecurity();
  security.SetAccessRuleProtection(true,false);
  const InheritanceFlags children=InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit;
  security.AddAccessRule(new FileSystemAccessRule(identity.User,FileSystemRights.FullControl,children,PropagationFlags.None,AccessControlType.Allow));
  security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),
   FileSystemRights.FullControl,children,PropagationFlags.None,AccessControlType.Allow));
  var descriptor=GCHandle.Alloc(security.GetSecurityDescriptorBinaryForm(),GCHandleType.Pinned);
  try{
    var path=Path.Combine(parent,prefix+Guid.NewGuid().ToString("N"));
   var attributes=new SecurityAttributes{Length=Marshal.SizeOf<SecurityAttributes>(),Descriptor=descriptor.AddrOfPinnedObject(),InheritHandle=false};
   if(!CreateDirectory(path,ref attributes))throw new Win32Exception(Marshal.GetLastWin32Error(),"无法创建安装临时目录。");
   return path;
  }finally{descriptor.Free();}
 }
 static void Shortcut(Environment.SpecialFolder location,string exe){
  var folder=Environment.GetFolderPath(location,Environment.SpecialFolderOption.Create);
  if(folder.Length==0)throw new IOException("未能定位快捷方式目录。");
  var path=Path.Combine(folder,"HiProx.lnk");
  dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
  dynamic link=shell.CreateShortcut(path);
  if(File.Exists(path)&&!String.Equals(link.TargetPath,exe,StringComparison.OrdinalIgnoreCase)){
   path=Path.Combine(folder,"HiProx (安装版).lnk");
   link=shell.CreateShortcut(path);
   if(File.Exists(path)&&!String.Equals(link.TargetPath,exe,StringComparison.OrdinalIgnoreCase))throw new IOException("同名快捷方式已存在。");
  }
  link.TargetPath=exe;link.WorkingDirectory=Path.GetDirectoryName(exe);link.Description="HiProx";link.Save();
  if(Legacy){
   using var hive=RegistryKey.OpenBaseKey(RegistryHive.CurrentUser,RegistryView.Registry32);
   using var registration=hive.OpenSubKey(OldKey,true);
   registration.SetValue(location==Environment.SpecialFolder.DesktopDirectory?"DesktopLink":"MenuLink",Path.GetFileName(path));
  }
 }
 static async Task Install(string path,string existing,bool desktop,bool menu,bool auto,bool launch,IProgress<string> progress,CancellationToken token,bool silent=false){
  var error=Validate(path,existing);if(error!="")throw new IOException(error);
  path=NormalizeDirectory(path);
  var exe=AppFile(path);
  var upgrade=existing!=null;
   token.ThrowIfCancellationRequested();
   Probe(path);
   if(upgrade)PreventDowngrade(InstalledVersion(path));
  var tmp=CreatePrivateTemp("HiProxSetup-");
   var payload=Path.Combine(tmp,Legacy||upgrade?"HiProx-full.nupkg":"Setup.exe");
   try{
    progress.Report("正在校验安装文件…");
    await Task.Run(()=>Extract(payload,Legacy||upgrade),token);
    token.ThrowIfCancellationRequested();
    await EnsureWebView(progress,token);
    token.ThrowIfCancellationRequested();
    if(Validate(path,existing)!="")throw new IOException("安装目录已变化，请重新选择。");
    if(upgrade){
     await Upgrade(path,payload,progress,token,silent);
     return;
    }
     bool available=true;
     using var guard=silent?null:new Mutex(false,AppMutex,out available);
     if(!available)throw new IOException("HiProx 正在运行。请先从托盘退出，再点击重试。");
     token.ThrowIfCancellationRequested();
    if(Legacy){
     progress.Report("正在安装兼容版并校验文件…");
     await Task.Run(()=>InstallLegacy(path,payload,false));
    }else{
     var start=new ProcessStartInfo(payload){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=tmp};
     // Velopack 1.2.161 panics while decoding trailing EXE_ARGS. Silent setup never launches the app.
     foreach(var arg in new[]{"--silent","--installto",path})start.ArgumentList.Add(arg);
     progress.Report("正在安装 HiProx…");
     using var process=Process.Start(start)??throw new IOException("无法启动安装服务。");
     // Keep the guard and payload until the worker is done, even if the window is closing.
     await process.WaitForExitAsync();
     if(process.ExitCode!=0||!File.Exists(Path.Combine(path,"Update.exe")))
      throw new IOException("安装未完成，请检查目录权限和文件占用。错误码 "+process.ExitCode);
     ValidateStaged(Path.Combine(path,"current"));
     using var key=Registry.CurrentUser.CreateSubKey(RegistryPath);
     key.SetValue("InstallPath",path);
    }
    progress.Report("正在配置快捷方式…");
    if(desktop)Shortcut(Environment.SpecialFolder.DesktopDirectory,exe);
    if(menu)Shortcut(Environment.SpecialFolder.Programs,exe);
    if(auto){
     using var run=Registry.CurrentUser.CreateSubKey(RunKey);
     run.SetValue("HiProx","\""+exe+"\" --tray");
    }
    guard?.Dispose();
    if(!token.IsCancellationRequested&&launch){using var started=StartClient(exe,0);}
   }finally{DeleteWork(tmp);}
  }
 const string SetupMutex="HiProx.Setup.LeemonWorks";
 sealed class SilentProgress:IProgress<string>{
  public void Report(string message){
   try{File.AppendAllText(Path.Combine(Path.GetTempPath(),"HiProxSetup.log"),$"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");}
   catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){Debug.WriteLine(e);}
  }
 }
 static int SilentInstall(string[] args){
  var log=new SilentProgress();
  try{
   if(args[0]!="--silent"||args.Length!=1&&(args.Length!=3||args[1]!="--installto"||string.IsNullOrWhiteSpace(args[2])))
    throw new ArgumentException("参数格式为 --silent [--installto <安装目录>]");
   using var setup=new Mutex(false,SetupMutex,out bool first);
   if(!first)throw new IOException("已有 HiProx 安装向导正在运行。");
   // Reserve the client name before any work, including component setup and repair.
   using var guard=new Mutex(false,AppMutex,out bool available);
   if(!available)throw new IOException("HiProx 正在运行，静默安装已停止。");
   var old=Registered();
   string path=args.Length==3?args[2]:old??DefaultPath;
   Install(path,old,false,true,false,false,log,CancellationToken.None,silent:true).GetAwaiter().GetResult();
   log.Report("静默安装完成。");
   return 0;
  }catch(Exception error){
   log.Report("静默安装失败 · "+error.Message);
   return 1;
  }
 }
 [STAThread] static int Main(string[] args){
  if(args.Contains("--silent"))return SilentInstall(args);
  var app=new Application();
#if SETUP_CHECKS
   if(args.Contains("--verify")){app.ShutdownMode=ShutdownMode.OnExplicitShutdown;return Verify();}
   if(args.Contains("--verify-upgrade"))return VerifyUpgrade();
#endif
   using var activate=new EventWaitHandle(false,EventResetMode.AutoReset,"HiProx.Setup.Activate.LeemonWorks");
   using var mutex=new Mutex(true,SetupMutex,out bool first);
   if(!first){
#if SETUP_CHECKS
    if(args.Contains("--verify-upgrade-installed"))return 3;
#endif
    activate.Set();return 0;
   }
   string old=Registered();
#if SETUP_CHECKS
   if(args.Contains("--verify-upgrade-installed"))return VerifyInstalledUpgrade(app,old);
#endif
   bool repair=false;
   if(old!=null&&Validate(old,old)==""){
    try{repair=InstalledVersion(NormalizeDirectory(old))==TargetVersion;}
    catch(Exception ex){Debug.WriteLine(ex);}
   }
   var window=new SetupWindow(old??DefaultPath,old!=null,p=>Validate(p,old),
    (p,d,m,a,l,progress,token)=>Install(p,old,d,m,a,l,progress,token),repair);
   var wait=ThreadPool.RegisterWaitForSingleObject(activate,(_,_)=>{
    window.Dispatcher.InvokeAsync(()=>{
     if(window.IsVisible)window.ActivateWizard();
    });
   },null,Timeout.Infinite,false);
   try{return app.Run(window);}
   finally{wait.Unregister(null);}
 }
}
