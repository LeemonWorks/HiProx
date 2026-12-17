#if NET6_0
using System.Net.Http.Json;
using System.Globalization;

sealed class TcpListener(IPAddress address,int port):System.Net.Sockets.TcpListener(address,port),IDisposable{
 public void Dispose()=>Stop();
}

static class LegacyIO {
 public static Task<string> ReadToEndAsync(this StreamReader reader,CancellationToken token)=>reader.ReadToEndAsync().WaitAsync(token);
 public static void ReadExactly(this Stream stream,byte[] data){
  for(int offset=0;offset<data.Length;){
   int n=stream.Read(data,offset,data.Length-offset);
   if(n==0)throw new EndOfStreamException();
   offset+=n;
  }
 }
 public static async Task<HttpResponseMessage> PatchAsJsonAsync<T>(this HttpClient http,string path,T value,CancellationToken token=default){
  using var content=JsonContent.Create(value);
  return await http.PatchAsync(path,content,token);
 }
}

record RuleNetwork(IPAddress BaseAddress,int PrefixLength){
 public static bool TryParse(string value,out RuleNetwork network){
  network=null;
  var parts=value.Split('/');
  if(parts.Length!=2||!IPAddress.TryParse(parts[0],out var ip)||
     !int.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out var prefix))return false;
  var bytes=ip.GetAddressBytes();
  if(prefix>bytes.Length*8)return false;
  for(int i=prefix;i<bytes.Length*8;i++)
   if((bytes[i/8]&(128>>(i%8)))!=0)return false;
  network=new(ip,prefix);
  return true;
 }
 public static RuleNetwork Parse(string value)=>TryParse(value,out var network)?network:throw new FormatException();
 public bool Contains(IPAddress ip){
  if(ip.IsIPv4MappedToIPv6&&BaseAddress.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork)ip=ip.MapToIPv4();
  if(ip.AddressFamily!=BaseAddress.AddressFamily)return false;
  var a=ip.GetAddressBytes();var b=BaseAddress.GetAddressBytes();
  for(int i=0;i<PrefixLength;i++)
   if(((a[i/8]^b[i/8])&(128>>(i%8)))!=0)return false;
  return true;
 }
 public override string ToString()=>$"{BaseAddress}/{PrefixLength}";
}
#endif

partial class Shell {
 VaultPreview legacyPreview;

 static string LegacySettingsPath(string folder){
  var path=Path.GetFullPath(Path.Combine(folder,"settings.bin"));
  if(!File.Exists(path))path=Path.GetFullPath(Path.Combine(folder,"data","settings.bin"));
  if(!File.Exists(path))throw new InvalidDataException("请选择含 settings.bin 的旧版 HiProx data 文件夹。");
  if(string.Equals(path,Path.GetFullPath(Store.FileOf("settings.bin")),StringComparison.OrdinalIgnoreCase))
   throw new InvalidDataException("请选择旧版的配置目录。");
  return path;
 }

 internal static Pref ReadLegacyConfig(string folder)=>ReadLegacyFile(LegacySettingsPath(folder),false);

 static Pref ReadLegacyFile(string path,bool validate){
  try{
   var bytes=ProtectedData.Unprotect(VaultReadLocal(path),null,DataProtectionScope.CurrentUser);
   if(validate)return VaultReadConfig(bytes,true);
   try{
    var p=JsonSerializer.Deserialize<Pref>(bytes);
    if(p?.Sources==null||p.Ui==null||p.Strategy==null||p.Rules==null||p.Sources.Any(x=>x==null||string.IsNullOrWhiteSpace(x.Body)))
     throw new InvalidDataException("旧配置内容不完整。");
    p.Ui.Validate();p.Strategy=p.Strategy.Validate();
    if(p.Ui is {Fast:300,Good:900,Slow:1800}){p.Ui.Fast=150;p.Ui.Good=250;p.Ui.Slow=400;}
    return p;
   }finally{CryptographicOperations.ZeroMemory(bytes);}
  }catch(VaultProblem error){throw new InvalidDataException(error.Message,error);}
  catch(JsonException error){throw new InvalidDataException("旧配置的数据格式无效。",error);}
 }

 async Task ImportLegacy(JsonElement message){
  if(pref.Sources.Count!=0)throw new InvalidDataException("已有订阅，请先备份并使用备份恢复功能。");
  if(message.TryGetProperty("token",out var confirmation)){
   var preview=legacyPreview;
   legacyPreview=null;
   try{
    string snapshot=await VaultApplyPreview(preview,confirmation.GetString(),updateStop.Token,true);
    if(!quitting)Log($"已从 {preview.Source} 导入旧版设置及 {preview.Config.Sources.Count} 份来源，旧目录文件已保留；"+snapshot);
   }catch(VaultProblem error){throw new InvalidDataException(error.Message,error);}
   return;
  }
  legacyPreview=null;
  const string title="选择旧版 HiProx 的 data 文件夹";
  #if NET6_0
  using var picker=new System.Windows.Forms.FolderBrowserDialog{Description=title,UseDescriptionForTitle=true,ShowNewFolderButton=false};
  if(picker.ShowDialog(new LegacyPickerOwner(new System.Windows.Interop.WindowInteropHelper(this).Handle))!=System.Windows.Forms.DialogResult.OK)return;
  var folder=picker.SelectedPath;
  #else
  var picker=new Microsoft.Win32.OpenFolderDialog{Title=title};
  if(picker.ShowDialog(this)!=true)return;
  var folder=picker.FolderName;
  #endif
  var (path,config)=await Task.Run(()=>{
   var file=LegacySettingsPath(folder);
   return (file,ReadLegacyFile(file,true));
  });
  if(quitting||!IsVisible)return;
  try{legacyPreview=VaultCreatePreview(config,path);}
  catch(VaultProblem error){throw new InvalidDataException(error.Message,error);}
  string Cell(string value)=>WebUtility.HtmlEncode(value);
  var rows=string.Concat(legacyPreview.Changes.Select(change=>
   $"<tr><th scope=\"row\">{Cell(change.Item)}</th><td>{Cell(change.Before)}</td><td>{Cell(change.After)}</td></tr>"));
  var content=$"<p>从 <bdi>{Cell(path)}</bdi> 导入。旧版文件保持原样，确认前不会写入当前设置；确认后会保留导入前快照。</p>"+
   (rows.Length==0?"<p>未发现配置差异。</p>":
    "<div class=\"vault-diff\"><table><thead><tr><th>项目</th><th>当前设置</th><th>导入后</th></tr></thead><tbody>"+rows+"</tbody></table></div>");
  var token=JsonSerializer.Serialize(legacyPreview.Token);
  await view.CoreWebView2.ExecuteScriptAsync("confirmPanel('旧版配置差异预览',"+JsonSerializer.Serialize(content)+
   ",'确认导入',ok=>{if(ok)send('legacyImport',{token:"+token+"})},'取消并保留当前设置')");
 }

 #if NET6_0
 sealed class LegacyPickerOwner(IntPtr handle):System.Windows.Forms.IWin32Window {
  public IntPtr Handle=>handle;
 }
 #endif
}
