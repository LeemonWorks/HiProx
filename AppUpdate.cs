using Velopack;
using Velopack.Sources;
using Microsoft.Win32;

static class AppUpdate {
 internal const string Repo="https://github.com/LeemonWorks/HiProx";
 #if !NET6_0
 internal static UpdateManager Manager()=>new(new GithubSource(Repo,null,false),new UpdateOptions{
 ExplicitChannel="win"
 });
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
 async Task CheckRelease(bool background){
  if(smoke||quitting||downloading)return;
  downloading=true;updateStatus="正在检查更新…";Render();
  try{
   #if NET6_0
   using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(20)};
   http.DefaultRequestHeaders.UserAgent.ParseAdd("HiProx/4");
   var json=await http.GetStringAsync("https://api.github.com/repos/LeemonWorks/HiProx/releases/latest",updateStop.Token);
   using var doc=JsonDocument.Parse(json);
   var info=doc.RootElement;
   var version=Version.Parse(info.GetProperty("tag_name").GetString().TrimStart('v'));
    var available=info.GetProperty("assets").EnumerateArray().Any(x=>x.GetProperty("name").GetString()=="HiProx-Setup.exe");
   readyRelease=available&&version>typeof(Program).Assembly.GetName().Version?version:null;
    updateStatus=readyRelease==null?"暂无更新":"发现新版本 "+version+"，请前往 GitHub 下载统一安装包 HiProx-Setup.exe，运行安装包即可升级。";
   #else
   updater??=AppUpdate.Manager();
   if(!updater.IsInstalled)throw new InvalidDataException("仅安装版支持在线更新。");
   var release=updater.UpdatePendingRestart;
   if(release==null){
    var update=await updater.CheckForUpdatesAsync().WaitAsync(updateStop.Token);
    if(update==null){updateStatus="暂无新版本";return;}
    release=update.TargetFullRelease;
    if(release.PackageId!="HiProx"||string.IsNullOrEmpty(release.SHA256))throw new InvalidDataException("更新包标识或校验值无效。");
    int last=-1;
    var progress=new Progress<int>(n=>{if(!quitting&&downloading&&n!=last){last=n;updateStatus=$"正在下载 {n}%";Render();}});
    await updater.DownloadUpdatesAsync(update,n=>((IProgress<int>)progress).Report(n),updateStop.Token);
   }
   if(quitting)return;
   if(release.PackageId!="HiProx"||string.IsNullOrEmpty(release.SHA256))throw new InvalidDataException("更新包标识或校验值无效。");
   readyRelease=release;updateStatus="版本 "+release.Version+" 已下载";
   if(background||!IsVisible){Log(updateStatus+"，请在设置中确认安装");return;}
   ShowRelease();
   #endif
  }catch(OperationCanceledException)when(quitting){}
  catch(Exception ex){
   updateStatus=ex is InvalidDataException?ex.Message:"暂时无法获取更新，请检查网络及 GitHub 发布状态。";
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
