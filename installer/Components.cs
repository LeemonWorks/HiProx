using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

static partial class Setup {
 static bool UseLegacy(Version os)=>os.Major<10||(os.Major==10&&os.Build<14393);
 internal static readonly bool Legacy=UseLegacy(Environment.OSVersion.Version);
 const string OldKey=@"Software\Microsoft\Windows\CurrentVersion\Uninstall\HiProx7";
 static string LegacyRoot(){
  using var hive=RegistryKey.OpenBaseKey(RegistryHive.CurrentUser,RegistryView.Registry32);
  using var key=hive.OpenSubKey(OldKey);
  return key?.GetValue("InstallLocation") as string;
 }
 [DllImport("WebView2Loader.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
 static extern int GetAvailableCoreWebView2BrowserVersionString(string folder,[MarshalAs(UnmanagedType.LPWStr)]out string result);
 static bool SupportedWeb(string value)=>Version.TryParse(value,out var v)&&v.Major>=109;
 internal static bool WebReady()=>GetAvailableCoreWebView2BrowserVersionString(null,out var value)==0&&SupportedWeb(value);
 static void VerifyFile(string path,string expected){
  using var stream=File.OpenRead(path);
  using var sha=SHA256.Create();
  if(Convert.ToHexString(sha.ComputeHash(stream))!=expected)
   throw new InvalidDataException("组件校验失败，请重新获取安装包。");
 }
 static string WebInstaller(){
  var path=Path.Combine(AppContext.BaseDirectory,"MicrosoftEdgeWebview2Setup.exe");
  VerifyFile(path,typeof(Setup).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a=>a.Key=="WebHash").Value);
  return path;
 }
 static async Task EnsureWebView(IProgress<string> progress,System.Threading.CancellationToken token){
  if(WebReady())return;
  progress.Report("正在通过微软服务安装 WebView2，请保持联网…");
  using var proc=Process.Start(new ProcessStartInfo(WebInstaller(),"/silent /install"){UseShellExecute=false})??throw new IOException("无法启动微软 WebView2 安装程序。");
  try{await proc.WaitForExitAsync(token).WaitAsync(TimeSpan.FromMinutes(5),token);}
  catch(TimeoutException){throw new IOException("微软 WebView2 安装超时，请检查网络并稍后重试。");}
  for(var i=0;i<10;i++){
   if(WebReady())return;
   await Task.Delay(500,token);
  }
  throw new IOException($"WebView2 未就绪（0x{proc.ExitCode:X8}）。请检查网络和 Windows 更新后重试。");
 }
 static string[] LegacyFiles(){
  using var r=new StreamReader(Resource("legacy"));
  return r.ReadToEnd().Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
 }
  static void StageLegacy(string folder,string package,CancellationToken token=default){
   using var zip=ZipFile.OpenRead(package);
   foreach(var line in LegacyFiles()){
    token.ThrowIfCancellationRequested();
   string name=line.Substring(65),dest=Path.Combine(folder,name);
   Directory.CreateDirectory(Path.GetDirectoryName(dest));
   if(name=="mihomo.exe"||name=="Country.mmdb"){
    var entry=zip.GetEntry("lib/app/"+name)??throw new InvalidDataException("安装包缺少内核或数据库。");
    entry.ExtractToFile(dest);
   }else File.Copy(Path.Combine(AppContext.BaseDirectory,name),dest);
   VerifyFile(dest,line.Substring(0,64));
  }
 }
 static void CleanKnown(string folder){
  if(!Directory.Exists(folder))return;
  foreach(var line in LegacyFiles()){
   var file=Path.Combine(folder,line.Substring(65));
   if(File.Exists(file))File.Delete(file);
  }
  foreach(var dir in Directory.GetDirectories(folder,"*",SearchOption.AllDirectories).OrderByDescending(d=>d.Length))
   if(!Directory.EnumerateFileSystemEntries(dir).Any())Directory.Delete(dir);
  if(!Directory.EnumerateFileSystemEntries(folder).Any())Directory.Delete(folder);
 }
 static bool HasLink(DirectoryInfo dir){
  if((dir.Attributes&FileAttributes.ReparsePoint)!=0)return true;
  foreach(var entry in dir.EnumerateFileSystemInfos())
   if((entry.Attributes&FileAttributes.ReparsePoint)!=0||entry is DirectoryInfo child&&HasLink(child))return true;
  return false;
 }
 static void ReplaceLegacy(string path,string package,bool upgrade){
  Directory.CreateDirectory(path);
  string current=Path.Combine(path,"current"),suffix=Guid.NewGuid().ToString("N");
  string stage=Path.Combine(path,"stage-"+suffix),old=Path.Combine(path,"old-"+suffix);
  if(upgrade){
   var info=new DirectoryInfo(current);
   if(HasLink(info))
    throw new IOException("原安装目录包含链接，请更换目录。");
  }
  try{
   StageLegacy(stage,package);
   if(upgrade)Directory.Move(current,old);
   try{Directory.Move(stage,current);}
   catch{if(upgrade)Directory.Move(old,current);throw;}
  }finally{CleanKnown(stage);}
  if(upgrade)CleanKnown(old);
 }
 static void InstallLegacy(string path,string package,bool upgrade){
  var uninstall=Path.Combine(path,"Uninstall.exe");
  var source=Path.Combine(AppContext.BaseDirectory,"Uninstall.exe");
  if(!File.Exists(source))throw new IOException("未找到卸载组件。");
  ReplaceLegacy(path,package,upgrade);
  File.Copy(source,uninstall,true);
  using var hive=RegistryKey.OpenBaseKey(RegistryHive.CurrentUser,RegistryView.Registry32);
  using var key=hive.CreateSubKey(OldKey);
  if(!upgrade)key.SetValue("MenuLink","None");
  key.SetValue("DisplayName","HiProx");
  key.SetValue("DisplayVersion",typeof(Setup).Assembly.GetName().Version.ToString(3));
  key.SetValue("InstallLocation",path);
  key.SetValue("DisplayIcon",AppFile(path));
  key.SetValue("UninstallString","\""+uninstall+"\"");
 }
}
