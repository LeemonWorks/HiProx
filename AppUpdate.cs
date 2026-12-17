using Velopack;
using Velopack.Sources;
using Microsoft.Win32;

static class AppUpdate {
 internal const string Repo="https://github.com/LeemonWorks/HiProx";
 internal const string Latest=Repo+"/releases/latest";
 internal const string Feed=Latest+"/download/";
 internal static Version Current=>Version.Parse(typeof(Program).Assembly.GetName().Version.ToString(3));
 internal static Version Validate(string id,string version,string file,string hash){
  if(id!="HiProx"||!Version.TryParse(version,out var v)||v.Build<0||v.Revision>=0||version!=v.ToString(3)||
     file!=$"HiProx-{version}-full.nupkg"||hash?.Length!=64||!hash.All(Uri.IsHexDigit))
   throw new InvalidDataException("更新清单不完整或版本不匹配，请稍后重试。");
  return v;
 }
 internal static string Failure(Exception e){
  var cause=e.GetBaseException();
  if(e is InvalidDataException)return e.Message;
  if(cause is OperationCanceledException or TimeoutException)return "连接 GitHub 超时，请重试或手动下载。";
  if(cause is HttpRequestException {StatusCode:System.Net.HttpStatusCode.TooManyRequests}||
     cause.Message.Contains("rate limit",StringComparison.OrdinalIgnoreCase))return "GitHub 请求已限流，请稍后重试或手动下载。";
  if(cause is HttpRequestException {StatusCode:System.Net.HttpStatusCode.Forbidden})return "GitHub 拒绝请求，可能已限流。请稍后重试或手动下载。";
  if(cause is HttpRequestException {StatusCode:System.Net.HttpStatusCode.NotFound})return "发布文件暂不可用，请稍后重试。";
  if(cause is UnauthorizedAccessException)return "无法写入更新目录，请检查文件夹权限。";
  if(cause is JsonException or FormatException)return "无法读取更新清单，请稍后重试。";
  if(e is HttpRequestException||cause is System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException)
   return "无法连接 GitHub，请检查网络或手动下载。";
  if(cause is IOException)return "更新文件读写失败，请检查磁盘空间和文件占用。";
  return "更新未完成，请重试或手动下载。";
 }
 internal static async Task<T> WithFallback<T>(Func<bool,Task<T>> check,CancellationToken token){
  try{return await check(false);}
  catch(Exception ex)when(!token.IsCancellationRequested&&ex is HttpRequestException or IOException or TimeoutException or OperationCanceledException or JsonException){
   token.ThrowIfCancellationRequested();
   return await check(true);
  }
 }
 #if !NET6_0
 internal static UpdateManager Manager(bool api=false)=>new(api?(IUpdateSource)new GithubSource(Repo,null,false):new SimpleWebSource(Feed),new UpdateOptions{
  ExplicitChannel="win"
 });
 #else
 internal static async Task<Version> LatestVersion(bool api,CancellationToken token){
  using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(20)};
  http.DefaultRequestHeaders.UserAgent.ParseAdd("HiProx/4");
  var url=api?"https://api.github.com/repos/LeemonWorks/HiProx/releases/latest":Feed+"releases.win.json";
  using var doc=JsonDocument.Parse(await http.GetStringAsync(url,token));
  var info=doc.RootElement;
  if(api){
   var tag=info.GetProperty("tag_name").GetString();
   if(tag?.StartsWith('v')==true&&Version.TryParse(tag.Substring(1),out var v)&&v.Build>=0&&v.Revision<0&&
      info.GetProperty("assets").EnumerateArray().Any(x=>x.GetProperty("name").GetString()=="HiProx-Setup.exe"))return v;
  }else{
   foreach(var item in info.GetProperty("Assets").EnumerateArray()){
    if(item.GetProperty("Type").GetString()=="Full")
     return Validate(item.GetProperty("PackageId").GetString(),item.GetProperty("Version").GetString(),item.GetProperty("FileName").GetString(),item.GetProperty("SHA256").GetString());
   }
  }
  throw new InvalidDataException("未找到适用的安装包，请查看发布页。");
 }
 #endif
 internal static Pref ReadLegacy(string folder){
  var dir=Directory.Exists(Path.Combine(folder,"data"))?Path.Combine(folder,"data"):folder;
  var file=new FileInfo(Path.Combine(dir,"settings.bin"));
  if(!file.Exists||file.Length<=0||file.Length>128*1024*1024)throw new InvalidDataException("请选择旧版 HiProx 的 data 文件夹。");
  if(string.Equals(file.FullName,Store.FileOf("settings.bin"),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("请选择旧版的配置目录。");
  var bytes=ProtectedData.Unprotect(File.ReadAllBytes(file.FullName),null,DataProtectionScope.CurrentUser);
  try{
   var p=JsonSerializer.Deserialize<Pref>(bytes);
   if(p?.Sources==null||p.Ui==null||p.Strategy==null||p.Rules==null||p.Sources.Any(x=>x==null||string.IsNullOrWhiteSpace(x.Body)))
    throw new InvalidDataException("旧配置内容不完整。");
   p.Ui.Validate();p.Strategy.Validate();
   if(p.Ui is {Fast:300,Good:900,Slow:1800}){p.Ui.Fast=150;p.Ui.Good=250;p.Ui.Slow=400;}
   return p;
  }finally{CryptographicOperations.ZeroMemory(bytes);}
 }
}

partial class Shell {
 readonly CancellationTokenSource updateStop=new();
 #if NET6_0
 Version readyRelease;
 #else
 UpdateManager updater;
 VelopackAsset readyRelease;
 #endif
 #if !NET6_0
 string updateToken="";
 #endif
 string updateStatus="";
 bool downloading;
 bool updateFailed;
 async Task CheckRelease(bool background){
  if(smoke||quitting||downloading)return;
  downloading=true;updateFailed=false;readyRelease=null;updateStatus="正在检查更新…";Render();
  try{
   #if NET6_0
   var version=await AppUpdate.WithFallback(api=>AppUpdate.LatestVersion(api,updateStop.Token),updateStop.Token);
   readyRelease=version>AppUpdate.Current?version:null;
   updateStatus=readyRelease==null?"已是最新版本 "+AppUpdate.Current:"发现新版本 "+version+"，请下载统一安装包升级。";
   #else
   async Task<UpdateInfo> Check(bool api){
    updater=AppUpdate.Manager(api);
    if(!updater.IsInstalled)throw new InvalidDataException("仅安装版支持在线更新。");
    if(api){updateStatus="正在通过 GitHub API 重新检查…";Render();}
    return await updater.CheckForUpdatesAsync().WaitAsync(updateStop.Token);
   }
   var update=await AppUpdate.WithFallback(Check,updateStop.Token);
   if(update==null){updateStatus="已是最新版本 "+AppUpdate.Current;return;}
   var release=update.TargetFullRelease;
   var target=AppUpdate.Validate(release.PackageId,release.Version.ToString(),release.FileName,release.SHA256);
   if(target<=AppUpdate.Current)throw new InvalidDataException("未发现更高版本。修复当前版本请使用统一安装包。");
   int last=-1;
   var progress=new Progress<int>(n=>{if(!quitting&&downloading&&readyRelease==null&&n!=last){last=n;updateStatus=$"正在下载 {n}%";Render();}});
   await updater.DownloadUpdatesAsync(update,n=>((IProgress<int>)progress).Report(n),updateStop.Token);
   if(quitting)return;
   readyRelease=release;updateStatus="版本 "+release.Version+" 已下载";
   if(background||!IsVisible){Log(updateStatus+"，请在设置中确认安装");return;}
   ShowRelease();
   #endif
  }catch(OperationCanceledException)when(quitting){}
  #if !NET6_0
  catch(Velopack.Exceptions.ChecksumFailedException){
   updateFailed=true;updateStatus="更新包校验失败，已停止安装。请重新下载。";
   if(!quitting)Log(updateStatus);
  }
  #endif
  catch(Exception ex){
   updateFailed=true;updateStatus=AppUpdate.Failure(ex);
   if(!quitting&&!background)Log(updateStatus);
  }finally{downloading=false;if(!quitting)Render();}
 }
 void ShowRelease(){
  #if NET6_0
  using var browser=Process.Start(new ProcessStartInfo(AppUpdate.Repo+"/releases/latest"){UseShellExecute=true});
  #else
  updateToken=Guid.NewGuid().ToString("N");
  view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new{kind="appUpdateOffer",
   current=typeof(Program).Assembly.GetName().Version.ToString(3),version=readyRelease.Version.ToString(),
   path=AppUpdate.Repo+"/releases",hash=readyRelease.SHA256,token=updateToken}));
  #endif
 }
 async Task UpdateCommand(string op,JsonElement msg){
  if(smoke||!IsVisible)return;
  if(op=="appUpdateManual"){
   using var browser=Process.Start(new ProcessStartInfo(AppUpdate.Latest){UseShellExecute=true});
   return;
  }
  if(op=="legacyImport"){
   if(pref.Sources.Count!=0)throw new InvalidDataException("已有订阅，请先备份并使用备份恢复功能。");
   #if NET6_0
   using var picker=new System.Windows.Forms.FolderBrowserDialog{Description="选择旧版 HiProx 的 data 文件夹",ShowNewFolderButton=false};
   if(picker.ShowDialog()!=System.Windows.Forms.DialogResult.OK)return;
   var folder=picker.SelectedPath;
   #else
   var picker=new OpenFolderDialog{Title="选择旧版 HiProx 的 data 文件夹"};
   if(picker.ShowDialog(this)!=true)return;
   var folder=picker.FolderName;
   #endif
   var p=await Task.Run(()=>AppUpdate.ReadLegacy(folder));
   if(quitting)return;
   if(p.Sources.Count==0){Store.Save("settings.bin",p);pref=p;generation++;}
   else await Apply(p);
   Log("已导入旧版设置和 "+p.Sources.Count+" 份订阅，原文件已保留");
   return;
  }
  if(op=="toggleUpdates"){
   var p=pref.Copy();p.CheckUpdates=!pref.CheckUpdates;
   Store.Save("settings.bin",p);pref=p;if(live!=null)live.Pref=p;
   Log(p.CheckUpdates?"启动时将自动检查更新":"已关闭自动检查");return;
  }
  if(op=="removeApp"){
   if(!File.Exists(InstalledApp.Updater)
   #if !NET6_0
    ||!AppUpdate.Manager().IsInstalled
   #endif
   )throw new InvalidDataException("未找到已安装的卸载程序。");
   RemoveData=msg.GetProperty("purge").GetBoolean();RemoveRequested=true;Quit();return;
  }
  if(op=="appUpdatePick"){
   if(readyRelease!=null)ShowRelease();else _=CheckRelease(false);
   return;
  }
  #if !NET6_0
  if(readyRelease==null||updateToken==""||msg.GetProperty("token").GetString()!=updateToken)throw new InvalidDataException("请重新检查更新。");
   if(!Version.TryParse(readyRelease.Version.ToString(),out var target)||target.Build<0||
      new Version(target.Major,target.Minor,target.Build)<=new Version(typeof(Program).Assembly.GetName().Version.ToString(3)))
    throw new InvalidDataException("更新包不是更新的版本，请重新检查。");
   updater.WaitExitThenApplyUpdates(readyRelease,false,true,CaptureRestart().Arguments().ToArray());
  updateToken="";Quit();
  #endif
 }
}
