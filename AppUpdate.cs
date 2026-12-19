using Velopack;
using Velopack.Sources;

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
 #endif
 internal static async Task<Version> LatestVersion(bool api,CancellationToken token){
   using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(20),MaxResponseContentBufferSize=2*1024*1024};
  http.DefaultRequestHeaders.UserAgent.ParseAdd("HiProx/"+Current);
  var url=api?"https://api.github.com/repos/LeemonWorks/HiProx/releases/latest":Feed+"releases.win.json";
  using var doc=JsonDocument.Parse(await http.GetStringAsync(url,token));
   var info=doc.RootElement;
   static JsonElement Property(JsonElement value,string name,JsonValueKind kind){
    if(value.ValueKind!=JsonValueKind.Object||!value.TryGetProperty(name,out var field)||field.ValueKind!=kind)
     throw new JsonException("更新清单字段无效。");
    return field;
   }
   static string Text(JsonElement value,string name)=>Property(value,name,JsonValueKind.String).GetString();
   if(api){
    var tag=Text(info,"tag_name");
    Property(info,"draft",JsonValueKind.False);
    Property(info,"prerelease",JsonValueKind.False);
    if(tag?.StartsWith('v')==true&&Version.TryParse(tag.Substring(1),out var v)&&v.Build>=0&&v.Revision<0&&
       Property(info,"assets",JsonValueKind.Array).EnumerateArray().Any(x=>Text(x,"name")=="HiProx-Setup.exe"))return v;
   }else{
    Version newest=null;
    foreach(var item in Property(info,"Assets",JsonValueKind.Array).EnumerateArray()){
     if(Text(item,"Type")!="Full")continue;
     var version=Validate(Text(item,"PackageId"),Text(item,"Version"),Text(item,"FileName"),Text(item,"SHA256"));
     if(newest==null||version>newest)newest=version;
    }
    if(newest!=null)return newest;
  }
  throw new InvalidDataException("未找到适用的安装包，请查看发布页。");
 }
 internal static string ReadNotes(JsonElement release,Version version){
  if(release.ValueKind!=JsonValueKind.Object||
     !release.TryGetProperty("tag_name",out var tag)||tag.ValueKind!=JsonValueKind.String||tag.GetString()!="v"+version||
     !release.TryGetProperty("draft",out var draft)||draft.ValueKind!=JsonValueKind.False||
     !release.TryGetProperty("prerelease",out var preview)||preview.ValueKind!=JsonValueKind.False||
     !release.TryGetProperty("body",out var body)||body.ValueKind!=JsonValueKind.String)return "";
  return body.GetString().Trim();
 }
 internal static async Task<string> ReleaseNotes(Version version,CancellationToken token){
  using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(8),MaxResponseContentBufferSize=2*1024*1024};
  http.DefaultRequestHeaders.UserAgent.ParseAdd("HiProx/"+Current);
  using var doc=JsonDocument.Parse(await http.GetStringAsync("https://api.github.com/repos/LeemonWorks/HiProx/releases/tags/v"+version,token));
  return ReadNotes(doc.RootElement,version);
 }
  internal static Pref ReadLegacy(string folder){
   return Shell.ReadLegacyConfig(folder);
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
 DateTime nextReleaseCheck;
 Version availableVersion,notifiedVersion;
 string releaseNotes="",sentNotes="";
 async Task Announce(Version version,bool background){
  if(availableVersion!=version){availableVersion=version;releaseNotes=sentNotes="";}
  if(version==null)return;
  if(background&&notifiedVersion!=version&&tray.Visible&&(!IsVisible||WindowState==System.Windows.WindowState.Minimized)){
   tray.ShowBalloonTip(5000,"HiProx "+version+" 可更新","打开 HiProx 查看更新说明",System.Windows.Forms.ToolTipIcon.Info);
  }
  notifiedVersion=version;
  Render();
  if(releaseNotes!="")return;
  try{releaseNotes=await AppUpdate.ReleaseNotes(version,updateStop.Token);}
  catch(Exception e)when(e is HttpRequestException or OperationCanceledException or JsonException){
   if(!quitting)Log("更新说明暂不可用 · "+AppUpdate.Failure(e));
  }
 }
  async Task CheckRelease(bool background){
   if(smoke||quitting||downloading||background&&(!pref.CheckUpdates||readyRelease!=null))return;
   nextReleaseCheck=DateTime.UtcNow.AddHours(1);
   #if !NET6_0
   updateToken="";
   #endif
   downloading=true;updateFailed=false;readyRelease=null;updateStatus="正在检查更新…";
   try{
    Render();
   if(background){
    var latest=await AppUpdate.WithFallback(api=>AppUpdate.LatestVersion(api,updateStop.Token),updateStop.Token);
    if(quitting||!pref.CheckUpdates){updateStatus="";return;}
    updateStatus=latest>AppUpdate.Current?"发现新版本 "+latest:"已是最新版本 "+AppUpdate.Current;
    await Announce(latest>AppUpdate.Current?latest:null,true);
    return;
   }
   #if NET6_0
   var version=await AppUpdate.WithFallback(api=>AppUpdate.LatestVersion(api,updateStop.Token),updateStop.Token);
   readyRelease=version>AppUpdate.Current?version:null;
   await Announce(readyRelease,false);
   updateStatus=readyRelease==null?"已是最新版本 "+AppUpdate.Current:"发现新版本 "+version+"，请下载统一安装包升级。";
   #else
   async Task<UpdateInfo> Check(bool api){
    updater=AppUpdate.Manager(api);
    if(!updater.IsInstalled)throw new InvalidDataException("仅安装版支持在线更新。");
    if(api){updateStatus="正在通过 GitHub API 重新检查…";Render();}
    return await updater.CheckForUpdatesAsync().WaitAsync(updateStop.Token);
   }
   var update=await AppUpdate.WithFallback(Check,updateStop.Token);
   if(update==null){await Announce(null,false);updateStatus="已是最新版本 "+AppUpdate.Current;return;}
   var release=update.TargetFullRelease;
   var target=AppUpdate.Validate(release.PackageId,release.Version.ToString(),release.FileName,release.SHA256);
   if(target<=AppUpdate.Current)throw new InvalidDataException("未发现更高版本。修复当前版本请使用统一安装包。");
   await Announce(target,false);
   int last=-1;
   var progress=new Progress<int>(n=>{if(!quitting&&downloading&&readyRelease==null&&n!=last){last=n;updateStatus=$"正在下载 {n}%";Render();}});
   await updater.DownloadUpdatesAsync(update,n=>((IProgress<int>)progress).Report(n),updateStop.Token);
   if(quitting)return;
   readyRelease=release;updateStatus="版本 "+release.Version+" 已下载";
   if(!IsVisible){Log(updateStatus+"，请在设置中确认安装");return;}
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
  }finally{downloading=false;if(updateFailed)nextReleaseCheck=DateTime.UtcNow.AddMinutes(15);if(!quitting)Render();}
 }
 void ShowRelease(){
  #if NET6_0
  using var browser=Process.Start(new ProcessStartInfo(AppUpdate.Repo+"/releases/latest"){UseShellExecute=true});
  #else
  updateToken=Guid.NewGuid().ToString("N");
  view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new{kind="appUpdateOffer",
   current=typeof(Program).Assembly.GetName().Version.ToString(3),version=readyRelease.Version.ToString(),
   notes=releaseNotes,path=AppUpdate.Repo+"/releases",hash=readyRelease.SHA256,token=updateToken}));
  #endif
 }
 async Task UpdateCommand(string op,JsonElement msg){
   if(smoke||quitting||!IsVisible)return;
  if(op=="appUpdateManual"){
   using var browser=Process.Start(new ProcessStartInfo(AppUpdate.Latest){UseShellExecute=true});
   return;
  }
   if(op=="legacyImport"){
    await ImportLegacy(msg);
   return;
  }
  if(op=="toggleUpdates"){
   var p=pref.Copy();p.CheckUpdates=!pref.CheckUpdates;
   Store.Save("settings.bin",p);pref=p;if(live!=null)live.Pref=p;
   Log(p.CheckUpdates?"启动时和每小时自动检查更新":"已关闭自动检查");
   if(p.CheckUpdates)_=CheckRelease(true);
   return;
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
   if(op!="appUpdateInstall"||downloading||readyRelease==null||updateToken==""||msg.GetProperty("token").GetString()!=updateToken)
    throw new InvalidDataException("请重新检查更新。");
    if(AppUpdate.Validate(readyRelease.PackageId,readyRelease.Version.ToString(),readyRelease.FileName,readyRelease.SHA256)<=AppUpdate.Current)
    throw new InvalidDataException("更新包不是更新的版本，请重新检查。");
   updater.WaitExitThenApplyUpdates(readyRelease,false,true,CaptureRestart().Arguments().ToArray());
  updateToken="";Quit();
  #endif
 }
}
