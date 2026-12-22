using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Encodings.Web;
using System.Text.Json.Serialization;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

partial class Shell {
 const int VaultLimit=32*1024*1024, VaultFileLimit=VaultLimit+4096;
 const int VaultRounds=600_000, VaultSalt=16, VaultNonce=12, VaultTag=16;
 static readonly byte[] vaultMagic=Encoding.ASCII.GetBytes("LEEMONVAULT\x01");
 static readonly byte[] vaultEntropy=Encoding.ASCII.GetBytes("LeemonProxy/Vault/Snapshot/v1");
 static readonly JsonSerializerOptions vaultJson=new(){
  UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping
 };
 static readonly Regex vaultSnapshotName=new(
  @"\A(?<time>\d{17})-[0-9a-f]{32}-(?<kind>apply|sources|rules|routing|settings|manual|restore)\.bin\z",RegexOptions.CultureInvariant);

 sealed record VaultOptions(int Keep,bool Automatic,bool WebDav);
 sealed record VaultSnapshot(string Id,DateTime Time,string Kind);
 sealed record VaultDifference(string Item,string Before,string After);
 sealed record VaultPreview(string Token,DateTime Expires,string Basis,Pref Config,string Source,VaultDifference[] Changes);
 sealed record VaultResult(string Request,string Status,string Message);
 sealed class VaultProblem(string message):Exception(message){}

 VaultOptions vaultOptions;
 VaultResult vaultResult;
 VaultPreview vaultPreview;
 VaultSnapshot[] vaultSnapshots;
 CancellationTokenSource vaultCancellation;
 bool vaultCanCancel;
 string vaultRequest,vaultAutomaticHash,vaultAutomaticSnapshot,vaultNewestSnapshot;
 static string VaultDirectory=>Store.FileOf("vault");

 VaultOptions VaultSettings(){
  if(vaultOptions!=null)return vaultOptions;
  var path=Store.FileOf("vault-options.bin");
  if(!File.Exists(path))return vaultOptions=new(10,true,false);
  var encrypted=VaultReadLocal(path,4096);
  var json=ProtectedData.Unprotect(encrypted,vaultEntropy,DataProtectionScope.CurrentUser);
  try{
   var options=JsonSerializer.Deserialize<VaultOptions>(json);
   if(options==null||options.Keep is <1 or >50)throw new VaultProblem("保险库设置无效");
   return vaultOptions=options;
  }finally{CryptographicOperations.ZeroMemory(json);}
 }

 VaultSnapshot[] VaultList(){
  if(vaultSnapshots!=null)return vaultSnapshots;
  return vaultSnapshots=(!Directory.Exists(VaultDirectory)?Enumerable.Empty<VaultSnapshot>():
   Directory.EnumerateFiles(VaultDirectory,"*.bin").Select(path=>{
    var id=Path.GetFileName(path);
    var match=vaultSnapshotName.Match(id);
    return match.Success&&DateTime.TryParseExact(match.Groups["time"].Value,"yyyyMMddHHmmssfff",
      CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var time)
     ?new VaultSnapshot(id,time,match.Groups["kind"].Value):null;
   }).Where(x=>x!=null)).OrderByDescending(x=>x.Time).ThenByDescending(x=>x.Id,StringComparer.Ordinal).ToArray();
 }

 object VaultState(){
  if(smoke)return null;
  if(vaultPreview?.Expires<=DateTime.UtcNow)vaultPreview=null;
  if(legacyPreview?.Expires<=DateTime.UtcNow)legacyPreview=null;
  VaultOptions options=null;
  string warning=null;
  VaultSnapshot[] snapshots=Array.Empty<VaultSnapshot>();
  try{options=VaultSettings();snapshots=VaultList();}
  catch(Exception){warning="无法读取本机保险库设置或快照";}
  var preview=vaultPreview;
  return new{
   keep=options?.Keep??10,automatic=options?.Automatic??false,webDav=options?.WebDav??false,warning,
   snapshots=snapshots.Select(x=>new{id=x.Id,time=x.Time,kind=x.Kind}),
   preview=preview==null?null:new{token=preview.Token,expires=preview.Expires,source=preview.Source,
    empty=preview.Config.Sources.Count==0,
    changes=preview.Changes.Select(x=>new{item=x.Item,before=x.Before,after=x.After})},
   result=vaultResult==null?null:new{request=vaultResult.Request,status=vaultResult.Status,message=vaultResult.Message},
   running=vaultRequest,canCancel=vaultCanCancel&&vaultCancellation?.IsCancellationRequested==false
  };
 }

 void CaptureSnapshot(Pref old,string reason){
  if(smoke||quitting)return;
  try{
   if(!VaultSettings().Automatic)return;
   string kind=reason switch{
     "sources" or "import" or "file" or "add" or "remove" or "update" or "updateOne" or "订阅更新" or "移除订阅"=>"sources",
     "saveRules" or "修改规则" or "远程规则集"=>"rules",
    "filters" or "routing" or "global"=>"routing",
     "settings" or "siteSettings" or "monitor" or "偏好设置"=>"settings",
    _=>"apply"
   };
   VaultSaveSnapshot(old,kind,true);
   if(!VaultPrune())Log("自动快照已保存，部分旧快照未能清理");
   }catch(Exception error){throw new InvalidDataException("无法保存变更前的自动快照，配置未应用",error);}
 }

 string VaultSaveSnapshot(Pref config,string kind,bool deduplicate=false){
  var json=VaultSerialize(config);
  try{
   string hash=deduplicate?Convert.ToHexString(SHA256.HashData(json)):null;
   if(deduplicate&&hash==vaultAutomaticHash&&vaultNewestSnapshot==vaultAutomaticSnapshot&&
      File.Exists(Path.Combine(VaultDirectory,vaultAutomaticSnapshot)))return vaultAutomaticSnapshot;
   Directory.CreateDirectory(VaultDirectory);
   string date=DateTime.UtcNow.ToString("yyyyMMddHHmmssfff",CultureInfo.InvariantCulture);
   string name=$"{date}-{Guid.NewGuid():N}-{kind}.bin";
   var encrypted=ProtectedData.Protect(json,vaultEntropy,DataProtectionScope.CurrentUser);
   VaultWriteAtomic(Path.Combine(VaultDirectory,name),encrypted,false);
   vaultSnapshots=null;
   vaultNewestSnapshot=name;
   vaultAutomaticHash=hash;
   vaultAutomaticSnapshot=deduplicate?name:null;
   return name;
  }finally{CryptographicOperations.ZeroMemory(json);}
 }

 bool VaultPrune(){
  bool success=true;
  try{
   foreach(var item in VaultList().OrderByDescending(x=>x.Id==vaultNewestSnapshot).Skip(VaultSettings().Keep)){
    try{File.Delete(Path.Combine(VaultDirectory,item.Id));}
    catch(Exception){success=false;}
   }
  }catch(Exception){success=false;}
  finally{vaultSnapshots=null;}
  return success;
 }

 static string VaultStage(string path,byte[] bytes){
  var temporary=Path.Combine(Path.GetDirectoryName(path),".hiprox-vault-"+Guid.NewGuid().ToString("N")+".tmp");
  try{
   using var file=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None);
   file.Write(bytes);file.Flush(true);
   return temporary;
  }catch{VaultTryDelete(temporary);throw;}
 }

 static void VaultTryDelete(string path){
  if(path==null)return;
  try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}
 }

 static void VaultWriteAtomic(string path,byte[] bytes,bool overwrite){
  var temporary=VaultStage(path,bytes);
  try{File.Move(temporary,path,overwrite);}
  finally{VaultTryDelete(temporary);}
 }

 static byte[] VaultReadLocal(string path,int maximum=VaultFileLimit){
  using var file=File.OpenRead(path);
  if(file.Length<=0||file.Length>maximum)throw new VaultProblem("备份为空或超出大小限制");
  var bytes=new byte[(int)file.Length];
  file.ReadExactly(bytes);
  if(file.ReadByte()!=-1)throw new VaultProblem("读取时文件发生变化，请重试");
  return bytes;
 }

 static byte[] VaultSerialize(Pref config){
  var json=JsonSerializer.SerializeToUtf8Bytes(config,vaultJson);
  if(json.Length<=VaultLimit)return json;
  CryptographicOperations.ZeroMemory(json);
  throw new VaultProblem("配置超过 32 MiB 备份上限");
 }

 static string VaultHash(Pref config){
  var json=VaultSerialize(config);
  try{return Convert.ToHexString(SHA256.HashData(json));}
  finally{CryptographicOperations.ZeroMemory(json);}
 }

 static byte[] VaultEncrypt(byte[] json,string password){
  int header=vaultMagic.Length+VaultSalt+VaultNonce;
  var bytes=new byte[header+json.Length+VaultTag];
  vaultMagic.CopyTo(bytes,0);
  var salt=bytes.AsSpan(vaultMagic.Length,VaultSalt);
  var nonce=bytes.AsSpan(vaultMagic.Length+VaultSalt,VaultNonce);
  RandomNumberGenerator.Fill(salt);RandomNumberGenerator.Fill(nonce);
  Span<byte> key=stackalloc byte[32];
  try{
   Rfc2898DeriveBytes.Pbkdf2(password.AsSpan(),salt,key,VaultRounds,HashAlgorithmName.SHA256);
   #if NET6_0
   using var aes=new AesGcm(key);
   #else
   using var aes=new AesGcm(key,VaultTag);
   #endif
   aes.Encrypt(nonce,json,bytes.AsSpan(header,json.Length),bytes.AsSpan(header+json.Length,VaultTag),bytes.AsSpan(0,header));
   return bytes;
  }finally{CryptographicOperations.ZeroMemory(key);}
 }

 static byte[] VaultDecrypt(byte[] bytes,string password){
  int header=vaultMagic.Length+VaultSalt+VaultNonce,length=bytes.Length-header-VaultTag;
  if(length<=0||length>VaultLimit||!bytes.AsSpan().StartsWith(vaultMagic))
   throw new VaultProblem("备份格式或版本不受支持");
  var json=new byte[length];
  Span<byte> key=stackalloc byte[32];
  try{
   Rfc2898DeriveBytes.Pbkdf2(password.AsSpan(),bytes.AsSpan(vaultMagic.Length,VaultSalt),key,VaultRounds,HashAlgorithmName.SHA256);
   #if NET6_0
   using var aes=new AesGcm(key);
   #else
   using var aes=new AesGcm(key,VaultTag);
   #endif
   aes.Decrypt(bytes.AsSpan(vaultMagic.Length+VaultSalt,VaultNonce),bytes.AsSpan(header,length),
    bytes.AsSpan(header+length,VaultTag),json,bytes.AsSpan(0,header));
   return json;
  }catch{CryptographicOperations.ZeroMemory(json);throw;}
  finally{CryptographicOperations.ZeroMemory(key);}
 }

 static void VaultCheckJson(JsonElement value){
  if(value.ValueKind==JsonValueKind.Object){
   var names=new HashSet<string>(StringComparer.Ordinal);
   foreach(var property in value.EnumerateObject()){
    if(!names.Add(property.Name))throw new VaultProblem("备份包含重复字段");
    VaultCheckJson(property.Value);
   }
  }else if(value.ValueKind==JsonValueKind.Array){
   foreach(var item in value.EnumerateArray())VaultCheckJson(item);
  }
 }

  static Pref VaultReadConfig(byte[] json,bool legacy=false){
  try{
   if(json.Length<=0||json.Length>VaultLimit)throw new VaultProblem("配置为空或超出大小限制");
   using var document=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=24});
   var root=document.RootElement;
   if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("Sources",out var sources)||sources.ValueKind!=JsonValueKind.Array)
    throw new VaultProblem("备份缺少来源列表");
   VaultCheckJson(root);
   var p=legacy?root.Deserialize<Pref>():root.Deserialize<Pref>(vaultJson);
   if(legacy){
    string RegionName(string value)=>value?.ToUpperInvariant() switch{
     "HK"=>"香港","JP"=>"日本","US"=>"美国","SG"=>"新加坡","TW"=>"台湾","KR"=>"韩国",
     "GB" or "UK"=>"英国","MY"=>"马来西亚","VN"=>"越南","DE"=>"德国","CA"=>"加拿大","FR"=>"法国","AU"=>"澳大利亚",_=>value
    };
    p.Region=RegionName(p.Region);p.Google=RegionName(p.Google);p.AI=RegionName(p.AI);
   }
   bool Text(string value,int max=32768)=>value!=null&&value.Length<=max&&!value.Contains('\0');
    bool ListOk(List<string> values)=>values!=null&&values.Count<=12000&&values.All(x=>Text(x));
    bool RouteListsOk(Dictionary<string,string[]> values,int max)=>values!=null&&values.Count<=32&&
     values.All(x=>Text(x.Key)&&x.Value!=null&&x.Value.Length<=max&&x.Value.All(sig=>Text(sig,256)));
   bool RegionOk(string region)=>region!=null&&(region==""||region=="其他"||Line.Areas.ContainsKey(region));
   if(!Text(p.Keywords)||!Text(p.ManualPrimary)||!Text(p.Last)||!Text(p.Backup)||!Text(p.Backup2)||!RegionOk(p.Region)||!RegionOk(p.Google)||!RegionOk(p.AI)||
      p.NodeRemarks==null||p.NodeRemarks.Count>12000||p.NodeRemarks.Any(pair=>!Text(pair.Key)||!Text(pair.Value,40)||pair.Value.Any(char.IsControl))||
      !ListOk(p.Exclude)||!ListOk(p.Favorites)||!ListOk(p.SiteHosts)||p.SiteHosts.Count>32||
      !ListOk(p.SitePins)||p.SitePins.Count>32||p.SitePins.Any(host=>!p.SiteHosts.Contains(host))||
       p.Selections==null||p.Selections.Count>32||p.Selections.Any(x=>!Text(x.Key)||!Text(x.Value))||
       !RouteListsOk(p.StandbySelections,2)||!RouteListsOk(p.FailedPrimaries,3000)||
      p.Parallel is <2 or >24||p.TimeoutSeconds is <2 or >8||
      p.Interval is not (10 or 15 or 30 or 60)||p.SiteSeconds is not (0 or 15 or 30 or 60 or 120 or 300)||
      p.MonitorSeconds is not (0 or 15 or 30 or 60 or 120)||p.Ui==null||p.Ui.WebTimeout is <2 or >30)
    throw new VaultProblem("备份中的设置值无效");
   if(p.Sources.Count>3000||p.Sources.Any(s=>s==null||!Text(s.Name)||!Text(s.Url)||!Text(s.Body,8_000_000)||
       string.IsNullOrWhiteSpace(s.Body)||!Text(s.Usage)||!Text(s.Remark)||s.RemainingPercent is <0 or >100||s.Hours is <0 or >720||
      (s.Url!=""&&(!Uri.TryCreate(s.Url,UriKind.Absolute,out var uri)||
       uri.Scheme is not ("https" or "http")||uri.Host.Length==0||uri.UserInfo!=""))))
     throw new VaultProblem("备份中的来源或订阅地址无效");
    try{
     foreach(var source in p.Sources)source.Request?.Validate();
    }catch(InvalidDataException){throw new VaultProblem("备份中的订阅下载设置无效");}
    try{
     if(p.SmartDns==null)throw new InvalidDataException("智能 DNS 配置无效");
     p.SmartDns.Validate();RemoteRules.Validate(p.RemoteRuleSets);
     p.Ui.Validate();p.Strategy=(p.Strategy??new()).Validate();
     p.SiteHosts=p.SiteHosts.Select(SiteProbe.Validate).Distinct(StringComparer.Ordinal).ToList();
     p.ValidateDownloadSource();
     p.SpeedBudgetMiB=SpeedBudget.Normalize(p.SpeedBudgetMiB);
     if(legacy&&p.Ui is {Fast:300,Good:900,Slow:1800}){p.Ui.Fast=150;p.Ui.Good=250;p.Ui.Slow=400;}
    }catch(InvalidDataException){throw new VaultProblem("备份中的网站检测或线路策略设置无效");}
   if(p.Rules==null||p.Rules.Count>10000||p.Rules.Any(r=>r==null||!Text(r.Value,1024)))
    throw new VaultProblem("备份中的自定义规则无效");
   for(int i=0;i<p.Rules.Count;i++){
    try{p.Rules[i]=p.Rules[i].Normalize();}
    catch(InvalidDataException){throw new VaultProblem($"备份中的第 {i+1} 条自定义规则无效");}
   }
   if(p.Sources.Count!=0){
    try{using var candidate=new Engine(p,_=>{});}
    catch(Exception){throw new VaultProblem("备份中的节点或分流配置无法通过校验");}
   }
   return p;
  }finally{CryptographicOperations.ZeroMemory(json);}
 }

 static VaultDifference[] VaultDiff(Pref current,Pref next){
  var rows=new List<VaultDifference>();
  void Add(bool changed,string item,string before="当前值",string after="有变化"){
   if(changed)rows.Add(new(item,before,after));
  }
   string Count(int count)=>count+" 项";
   string Toggle(bool enabled)=>enabled?"开启":"关闭";
   string Region(string region)=>region==""?"不限":region=="其他"||Line.Areas.ContainsKey(region??"")?region:"未识别";
   bool SameSource(Source before,Source after){
    if(before==null||after==null)return before==after;
    if((before with{Request=null})!=(after with{Request=null}))return false;
    var left=before.Request??new();
    var right=after.Request??new();
    if((left with{Headers=null})!=(right with{Headers=null}))return false;
    if(left.Headers==null||right.Headers==null)return left.Headers==right.Headers;
    return left.Headers.Count==right.Headers.Count&&left.Headers.All(header=>right.Headers.Any(other=>
     header.Key.Equals(other.Key,StringComparison.OrdinalIgnoreCase)&&header.Value==other.Value));
   }
   string DescribeSource(Source source)=>source==null?"无":
    (source.Url==""?"本地来源":"远程订阅")+" · "+(source.Hours==0?"不自动更新":$"{source.Hours} 小时周期");
   Add(current.Sources.Count!=next.Sources.Count,"订阅 / 本地来源数量",Count(current.Sources.Count),Count(next.Sources.Count));
  for(int i=0;i<Math.Min(40,Math.Max(current.Sources.Count,next.Sources.Count));i++){
   var before=current.Sources.ElementAtOrDefault(i);
   var after=next.Sources.ElementAtOrDefault(i);
    if(SameSource(before,after))continue;
    string detail=before==null?"新增":after==null?"移除":
     SameSource(before with{Updated=after.Updated,Expires=after.Expires,RemainingPercent=after.RemainingPercent,Usage=after.Usage},after)?"订阅状态更新":"内容或设置变化";
    Add(true,$"来源 #{i+1}",DescribeSource(before),DescribeSource(after)+"（"+detail+"）");
   }
   if(current.Sources.Skip(40).Zip(next.Sources.Skip(40)).Any(pair=>!SameSource(pair.First,pair.Second))||
      Math.Max(current.Sources.Count,next.Sources.Count)>40&&current.Sources.Count!=next.Sources.Count)Add(true,"第 41 项起的来源");
  Add(JsonSerializer.Serialize(current.RemoteRuleSets)!=JsonSerializer.Serialize(next.RemoteRuleSets),"远程规则集",Count(current.RemoteRuleSets.Count),Count(next.RemoteRuleSets.Count)+"（内容或顺序变化）");
  Add(JsonSerializer.Serialize(current.SmartDns)!=JsonSerializer.Serialize(next.SmartDns),"智能 DNS",current.SmartDns.Enabled?"开启":"关闭",next.SmartDns.Enabled?"开启（含候选配置）":"关闭");
  Add(!current.Rules.SequenceEqual(next.Rules),"自定义规则",Count(current.Rules.Count),Count(next.Rules.Count)+"（内容或顺序变化）");
  Add(!current.Exclude.SequenceEqual(next.Exclude)||current.Keywords!=next.Keywords,"节点筛选");
  Add(!current.NodeRemarks.OrderBy(x=>x.Key).SequenceEqual(next.NodeRemarks.OrderBy(x=>x.Key)),"线路备注",Count(current.NodeRemarks.Count),Count(next.NodeRemarks.Count)+"（内容变化）");
  Add(!current.Favorites.SequenceEqual(next.Favorites),"收藏",Count(current.Favorites.Count),Count(next.Favorites.Count)+"（内容变化）");
  Add(current.Global!=next.Global||current.DirectMode!=next.DirectMode,"代理模式",current.DirectMode?"直连":current.Global?"全局":"规则",next.DirectMode?"直连":next.Global?"全局":"规则");
  Add(current.Strict!=next.Strict,"严格地区匹配",Toggle(current.Strict),Toggle(next.Strict));
  Add(current.Region!=next.Region,"主线路地区",Region(current.Region),Region(next.Region));
  Add(current.Google!=next.Google,"Google 地区",Region(current.Google),Region(next.Google));
  Add(current.AI!=next.AI,"AI 地区",Region(current.AI),Region(next.AI));
   Add(current.ManualPrimary!=next.ManualPrimary||current.Last!=next.Last||current.Backup!=next.Backup||current.Backup2!=next.Backup2||
    current.Selections.Count!=next.Selections.Count||current.Selections.Any(x=>next.Selections.GetValueOrDefault(x.Key)!=x.Value)||
    !SameRouteLists(current.StandbySelections,next.StandbySelections),"已记忆线路 / 首选备用");
   Add(!SameRouteLists(current.FailedPrimaries,next.FailedPrimaries),"故障转移记录");
   Add(current.Auto!=next.Auto,"自动更新订阅",Toggle(current.Auto),Toggle(next.Auto));
   Add(current.CheckUpdates!=next.CheckUpdates,"启动时和每小时检查应用更新",Toggle(current.CheckUpdates),Toggle(next.CheckUpdates));
  Add(current.Connect!=next.Connect,"启动时连接",Toggle(current.Connect),Toggle(next.Connect));
  Add(current.Interval!=next.Interval,"线路检测间隔",current.Interval+" 秒",next.Interval+" 秒");
  Add(current.Parallel!=next.Parallel,"检测并发",Count(current.Parallel),Count(next.Parallel));
  Add(current.TimeoutSeconds!=next.TimeoutSeconds,"检测超时",current.TimeoutSeconds+" 秒",next.TimeoutSeconds+" 秒");
   string Period(int seconds)=>seconds==0?"手动":seconds+" 秒";
   Add(current.SiteSeconds!=next.SiteSeconds,"网站检测周期",Period(current.SiteSeconds),Period(next.SiteSeconds));
   Add(!current.SiteHosts.SequenceEqual(next.SiteHosts),"网站检测列表",Count(current.SiteHosts.Count),Count(next.SiteHosts.Count)+"（内容或顺序变化）");
   Add(current.MonitorSeconds!=next.MonitorSeconds,"出口检测周期",Period(current.MonitorSeconds),Period(next.MonitorSeconds));
   Add(current.ReferenceCheck!=next.ReferenceCheck,"参考出口检测",Toggle(current.ReferenceCheck),Toggle(next.ReferenceCheck));
  Add(current.NotifyExit!=next.NotifyExit,"出口通知",Toggle(current.NotifyExit),Toggle(next.NotifyExit));
  Add(current.WarnUsage!=next.WarnUsage,"流量提醒",Toggle(current.WarnUsage),Toggle(next.WarnUsage));
   Add(current.Compact!=next.Compact,"紧凑布局",Toggle(current.Compact),Toggle(next.Compact));
   Add(current.DownloadSource!=next.DownloadSource||current.DownloadUrl!=next.DownloadUrl,"下载测速源");
   Add(current.SpeedBudgetMiB!=next.SpeedBudgetMiB,"测速流量预算",$"{current.SpeedBudgetMiB} MiB",$"{next.SpeedBudgetMiB} MiB");
  Add(JsonSerializer.Serialize(current.Ui,vaultJson)!=JsonSerializer.Serialize(next.Ui,vaultJson),"界面与桌面偏好");
  var oldStrategy=current.Strategy??new StrategySettings();
  var newStrategy=next.Strategy??new StrategySettings();
    string StrategyMode(string mode)=>mode switch{
     "manual"=>"手动","performance"=>"综合优选","speed"=>"下载速度优先","latency"=>"延迟优先",_=>"稳定优先"
    };
   Add(oldStrategy.Mode!=newStrategy.Mode,"线路策略",StrategyMode(oldStrategy.Mode),StrategyMode(newStrategy.Mode));
   Add(oldStrategy.MainTimeoutSeconds!=newStrategy.MainTimeoutSeconds,"主线路超时",Period(oldStrategy.MainTimeoutSeconds),Period(newStrategy.MainTimeoutSeconds));
    Add(oldStrategy.FailoverFailures!=newStrategy.FailoverFailures,"故障切换阈值",$"{oldStrategy.FailoverFailures} 次",$"{newStrategy.FailoverFailures} 次");
    Add(oldStrategy.Backup1Seconds!=newStrategy.Backup1Seconds,"第一备用检测周期",Period(oldStrategy.Backup1Seconds),Period(newStrategy.Backup1Seconds));
    Add(oldStrategy.Backup2Seconds!=newStrategy.Backup2Seconds,"第二备用检测周期",Period(oldStrategy.Backup2Seconds),Period(newStrategy.Backup2Seconds));
    Add(oldStrategy.OrdinarySeconds!=newStrategy.OrdinarySeconds,"普通线路检测周期",Period(oldStrategy.OrdinarySeconds),Period(newStrategy.OrdinarySeconds));
  Add(oldStrategy!=newStrategy,"稳定性与连接参数");
  Add(oldStrategy.TestUrl!=newStrategy.TestUrl,"自定义测速地址");
  Add(oldStrategy.Dns!=newStrategy.Dns,"自定义 DNS");
  string Port(int port)=>port==0?"自动分配":port.ToString(CultureInfo.InvariantCulture);
  Add(oldStrategy.Port!=newStrategy.Port,"本机混合端口",Port(oldStrategy.Port),Port(newStrategy.Port));
  return rows.ToArray();
  }

  static bool SameRouteLists(Dictionary<string,string[]> left,Dictionary<string,string[]> right)=>
   (left?.Count??0)==(right?.Count??0)&&
   (left==null||left.All(x=>right.TryGetValue(x.Key,out var signatures)&&x.Value.SequenceEqual(signatures)));

   VaultPreview VaultCreatePreview(Pref config,string source)=>
   new(Guid.NewGuid().ToString("N"),DateTime.UtcNow.AddMinutes(10),VaultHash(pref),config,source,VaultDiff(pref,config));

 static string VaultText(JsonElement m,string key,int max){
  if(m.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.String&&value.GetString() is string text&&text.Length<=max)return text;
  throw new VaultProblem("操作参数无效");
 }

 static string VaultPassword(JsonElement m,bool creating){
  var password=VaultText(m,"password",256);
  if(string.IsNullOrWhiteSpace(password)||password.Contains('\0')||(creating&&password.Length<12))
   throw new VaultProblem(creating?"加密密码至少 12 个字符":"请输入备份的加密密码");
  if(creating&&password!=VaultText(m,"confirmation",256))throw new VaultProblem("两次输入的加密密码不一致");
  return password;
 }

 void VaultStopCancelling(){
  vaultCanCancel=false;
  Render();
 }

  async Task<string> VaultApplyPreview(VaultPreview preview,string confirmation,CancellationToken token,bool legacy=false){
   if(preview==null||preview.Expires<=DateTime.UtcNow||confirmation!=preview.Token||VaultHash(pref)!=preview.Basis)
   throw new VaultProblem("预览已过期或当前配置已变化，请重新预览");
  var incoming=preview.Config;
  var old=live;
  bool oldTun=old is {TunOn:true,Dead:false};
  if(oldTun&&!elevated&&!await Task.Run(TunService.Matches))throw new VaultProblem("请先在诊断页修复网络服务");
  Engine candidate=null;
  string staged=null;
  bool proxyAttempted=false,tunAttempted=false,committed=false;
  string recoverySnapshot=null,previousNewest=vaultNewestSnapshot;
  Action oldSelectionChanged=old?.SelectionChanged;
  ProxyState journal=null;
  var target=Store.FileOf("settings.bin");
  try{
   if(incoming.Sources.Count>0){
     candidate=new Engine(incoming,_=>{}){PrepareTun=oldTun,SpeedBudgetMiB=SpeedBudget.Normalize(incoming.SpeedBudgetMiB)};
     starting=candidate;
    await candidate.Start(old);
    token.ThrowIfCancellationRequested();
    await candidate.Warm();
    token.ThrowIfCancellationRequested();
     if(candidate.Dead||(!legacy||old is {Dead:false})&&
        candidate.Routes.Any(route=>route.Active?.Q.Ready(DateTime.UtcNow)!=true))
     throw new VaultProblem("候选线路未通过验证，原配置未更改");
    candidate.Remember(incoming);
   }
   if(quitting)throw new OperationCanceledException();
   token.ThrowIfCancellationRequested();
   if(VaultHash(pref)!=preview.Basis)throw new VaultProblem("校验期间当前配置已变化，请重新预览");
   var json=VaultSerialize(incoming);
   try{staged=VaultStage(target,ProtectedData.Protect(json,null,DataProtectionScope.CurrentUser));}
   finally{CryptographicOperations.ZeroMemory(json);}
   recoverySnapshot=VaultSaveSnapshot(pref,"restore");
   if(old!=null&&ProxyState.Own(old.Port)){
    journal=Store.Load<ProxyState>("restore.bin");
    if(journal.Our!="127.0.0.1:"+old.Port)throw new VaultProblem("系统代理的恢复记录无法验证");
   }
    if(!legacy)VaultStopCancelling();
   if(old!=null)old.SelectionChanged=null;
   if(oldTun){
    tunAttempted=true;
    await old.SetTun(false);
    if(quitting)throw new OperationCanceledException();
    if(candidate!=null)await candidate.SetTun(true);
    if(quitting)throw new OperationCanceledException();
   }
   if(journal!=null&&candidate?.Port!=old.Port){
    if(!ProxyState.Own(old.Port))throw new VaultProblem("系统代理在切换时已变化");
    proxyAttempted=true;
    if(candidate==null)ProxyState.Restore();else ProxyState.Change(old.Port,candidate.Port);
   }
    void Commit(){
     if(quitting)throw new OperationCanceledException();
     File.Move(staged,target,true);
    }
    if(candidate==null)Commit();
    else await candidate.CommitPortHandoff(old,Commit);
   committed=true;
   pref=incoming;live=candidate;starting=null;
   generation++;lastPoll=default;failures=0;uRate=dRate="—";
  }catch{
   bool recovered=true;
   if(!quitting){
    if(candidate!=null){
     try{candidate.Dispose();}catch(Exception){recovered=false;}
    }
    if(proxyAttempted){
     try{
      if(candidate!=null&&ProxyState.Own(candidate.Port))ProxyState.Change(candidate.Port,old.Port);
      else if(!ProxyState.Own(old.Port)&&candidate==null)ProxyState.Enable(old.Port);
      if(!ProxyState.Own(old.Port))recovered=false;
      else Store.Save("restore.bin",journal);
     }catch(Exception){recovered=false;}
    }
    if(tunAttempted){
     try{if(!old.TunOn||old.AdapterMissing())await old.SetTun(true);}
     catch(Exception){recovered=false;}
    }
   }
   if(!recovered)throw new VaultProblem("恢复失败，原配置文件未更改，但旧系统代理或 TUN 未能完全恢复");
   throw;
  }finally{
   if(!committed&&starting==candidate)starting=null;
   if(!committed&&candidate is {Closed:false})try{candidate.Dispose();}catch(Exception){}
   if(!committed&&old!=null)old.SelectionChanged=oldSelectionChanged;
   VaultTryDelete(staged);
   if(!committed&&recoverySnapshot!=null&&!quitting){
    VaultTryDelete(Path.Combine(VaultDirectory,recoverySnapshot));
    vaultNewestSnapshot=previousNewest;
    vaultSnapshots=null;
   }
  }
   bool cleanup=true;
  try{
    ResetMainExit();ResetSites();CancelHealth();DnsNetworkChanged();updateErrors.Clear();
    if(candidate!=null){
     AttachJournal(candidate);
     candidate.Log=Log;
    candidate.Sampled=MonitorSample;
    candidate.SelectionChanged=()=>{
     if(candidate!=live||quitting)return;
     try{candidate.Remember(pref);Store.Save("settings.bin",pref);}
     catch(Exception){Log("保留线路失败");}
    };
    candidate.Tick();candidate.BeginChecks();
   }
  }catch(Exception){cleanup=false;}
  try{old?.Dispose();}catch(Exception){cleanup=false;}
  if(!VaultPrune())cleanup=false;
   var snapshotPath=Path.Combine(VaultDirectory,recoverySnapshot);
   return (cleanup?"已保留变更前快照：":"部分旧资源或快照未能清理；已保留变更前快照：")+snapshotPath;
 }

 async Task<byte[]> VaultDav(JsonElement m,byte[] upload,CancellationToken cancellation){
  if(!VaultSettings().WebDav)throw new VaultProblem("请先在保险库设置中启用 WebDAV");
  var address=VaultText(m,"address",2048).Trim();
  int pathStart=address.IndexOf('/',Math.Min(address.Length,8));
  if(!address.StartsWith("https://",StringComparison.OrdinalIgnoreCase)||
     address.Any(c=>char.IsControl(c)||c=='\\')||address.Contains('?')||address.Contains('#')||
     !Uri.TryCreate(address,UriKind.Absolute,out var uri)||uri.Scheme!=Uri.UriSchemeHttps||uri.Host.Length==0||
     uri.UserInfo!=""||uri.AbsolutePath.EndsWith('/')||pathStart<0||address.AsSpan(8,pathStart-8).Contains('@'))
   throw new VaultProblem("请输入不含凭据、查询或片段的 HTTPS 文件地址");
  var user=VaultText(m,"user",256);
  var secret=VaultText(m,"webPassword",1024);
  if(user.Contains(':')||user.Any(char.IsControl)||secret.Any(char.IsControl)||(user.Length==0)!=(secret.Length==0))
   throw new VaultProblem("请提供有效的 WebDAV 用户名和密码，或将两者都留空");
  if(secret.Length!=0&&secret==VaultText(m,"password",256))
   throw new VaultProblem("备份密码必须与 WebDAV 登录密码不同");

  AuthenticationHeaderValue auth=null;
  if(user.Length>0){
   var credentials=Encoding.UTF8.GetBytes(user+":"+secret);
   try{auth=new("Basic",Convert.ToBase64String(credentials));}
   finally{CryptographicOperations.ZeroMemory(credentials);}
  }
  using var client=new HttpClient(new HttpClientHandler{
   AllowAutoRedirect=false,UseProxy=false,UseCookies=false,UseDefaultCredentials=false,
   CheckCertificateRevocationList=true
  }){Timeout=Timeout.InfiniteTimeSpan};
  using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
  timeout.CancelAfter(TimeSpan.FromSeconds(60));
  var token=timeout.Token;
  HttpRequestMessage Request(HttpMethod method){
   var request=new HttpRequestMessage(method,uri);
   request.Headers.Authorization=auth;
   request.Headers.CacheControl=new(){NoCache=true,NoStore=true};
   return request;
  }
  void CheckStatus(HttpResponseMessage response){
   int code=(int)response.StatusCode;
   if(code is >=300 and <400)throw new VaultProblem("WebDAV 返回重定向；请填写最终的 HTTPS 文件地址");
   if(code==412)throw new VaultProblem("远端文件已变化，上传未覆盖，请重新操作");
   if(!response.IsSuccessStatusCode)throw new VaultProblem("WebDAV 请求失败 · HTTP "+code);
  }
  if(upload!=null){
   using var head=Request(HttpMethod.Head);
   using var info=await client.SendAsync(head,HttpCompletionOption.ResponseHeadersRead,token);
   using var put=Request(HttpMethod.Put);
   if(info.StatusCode==HttpStatusCode.NotFound)put.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
   else{
    CheckStatus(info);
    var tag=info.Headers.ETag;
    if(tag==null||tag.IsWeak||tag.Tag=="*")throw new VaultProblem("服务器未提供强 ETag，无法安全覆盖远端文件");
    put.Headers.IfMatch.Add(tag);
   }
   put.Content=new ByteArrayContent(upload);
   put.Content.Headers.ContentType=new("application/octet-stream");
   using var sent=await client.SendAsync(put,HttpCompletionOption.ResponseHeadersRead,token);
   CheckStatus(sent);
   if(sent.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.NoContent))
    throw new VaultProblem("服务器未确认完成写入，请检查远端文件");
   return null;
  }
  using var get=Request(HttpMethod.Get);
  using var response=await client.SendAsync(get,HttpCompletionOption.ResponseHeadersRead,token);
  CheckStatus(response);
  if(response.StatusCode!=HttpStatusCode.OK)throw new VaultProblem("服务器未返回完整备份");
  if(response.Content.Headers.ContentLength>VaultFileLimit)throw new VaultProblem("远端备份超出大小限制");
  using var stream=await response.Content.ReadAsStreamAsync(token);
  using var content=new MemoryStream();
  var buffer=new byte[65536];
  int read;
  while((read=await stream.ReadAsync(buffer.AsMemory(),token))!=0){
   if(content.Length+read>VaultFileLimit)throw new VaultProblem("远端备份超出大小限制");
   content.Write(buffer,0,read);
  }
  return content.ToArray();
 }

 async Task<string> VaultRun(string op,JsonElement m,CancellationToken token){
  switch(op){
   case "vaultOptions":{
    int keep=m.GetProperty("keep").GetInt32();
    if(keep is <1 or >50)throw new VaultProblem("快照保留数量必须为 1–50");
    var options=new VaultOptions(keep,m.GetProperty("automatic").GetBoolean(),m.GetProperty("webDav").GetBoolean());
    var data=JsonSerializer.SerializeToUtf8Bytes(options);
    VaultWriteAtomic(Store.FileOf("vault-options.bin"),ProtectedData.Protect(data,vaultEntropy,DataProtectionScope.CurrentUser),true);
    vaultOptions=options;
    return VaultPrune()?"已保存保险库设置":"已保存设置，部分旧快照未能清理";
   }
    case "vaultSnapshot":{
     VaultSettings();
     var id=VaultSaveSnapshot(pref,"manual");
     return (VaultPrune()?"已创建手动快照：":"部分旧快照未能清理；已创建快照：")+Path.Combine(VaultDirectory,id);
    }
   case "vaultPreviewSnapshot":{
    var id=VaultText(m,"snapshot",64);
    if(!vaultSnapshotName.IsMatch(id)||!VaultList().Any(x=>x.Id==id))throw new VaultProblem("快照不存在或已清理");
    var encrypted=VaultReadLocal(Path.Combine(VaultDirectory,id));
    var config=await Task.Run(()=>VaultReadConfig(ProtectedData.Unprotect(encrypted,vaultEntropy,DataProtectionScope.CurrentUser)),token);
    token.ThrowIfCancellationRequested();
     vaultPreview=VaultCreatePreview(config,"本机快照");
    return "已生成快照回滚预览";
   }
   case "vaultDiscard":
    vaultPreview=null;
    return "已取消恢复，原配置未更改";
    case "vaultRestore":{
     var preview=vaultPreview;
     vaultPreview=null;
     var result=await VaultApplyPreview(preview,VaultText(m,"token",32),token);
     return "配置已恢复"+(Path.IsPathFullyQualified(preview.Source)?"："+preview.Source:"")+"；"+result;
    }
   case "vaultExport":
   case "vaultUpload":{
    string password=VaultPassword(m,true);
    bool local=op=="vaultExport";
    string path=null;
    if(local){
      var dialog=new SaveFileDialog{Title="导出 HiProx 密码加密备份",FileName="HiProx-"+DateTime.Now.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+".hiprox",
      DefaultExt=".hiprox",Filter="HiProx 加密备份|*.hiprox",AddExtension=true,OverwritePrompt=true};
     if(dialog.ShowDialog(this)!=true)throw new OperationCanceledException();
     path=dialog.FileName;
     if(!Path.GetExtension(path).Equals(".hiprox",StringComparison.OrdinalIgnoreCase))throw new VaultProblem("备份文件须使用 .hiprox 扩展名");
    }else if(!VaultSettings().WebDav)throw new VaultProblem("请先在保险库设置中启用 WebDAV");
    token.ThrowIfCancellationRequested();
    var config=pref.Copy();
    var encrypted=await Task.Run(()=>{
     var data=VaultSerialize(config);
     try{return VaultEncrypt(data,password);}
     finally{CryptographicOperations.ZeroMemory(data);}
    },token);
    token.ThrowIfCancellationRequested();
    if(local){
     VaultWriteAtomic(path,encrypted,true);
      return "已导出密码加密备份："+path;
    }
    await VaultDav(m,encrypted,token);
    return "WebDAV 加密备份已上传";
   }
   case "vaultImport":
   case "vaultDownload":{
    bool local=op=="vaultImport";
     bool legacy=local&&m.TryGetProperty("legacy",out var flag)&&flag.ValueKind==JsonValueKind.True;
     string password=legacy?null:VaultPassword(m,false);
     string path=null;
     byte[] encrypted;
     if(local){
      var dialog=new OpenFileDialog{Title=legacy?"选择旧版 Windows 账户备份":"选择 HiProx 密码加密备份",
       Filter="HiProx 加密备份|*.hiprox;*.proxyhelm;*.leemon|所有文件|*.*",CheckFileExists=true};
      if(dialog.ShowDialog(this)!=true)throw new OperationCanceledException();
      path=dialog.FileName;
      encrypted=VaultReadLocal(path);
     }else encrypted=await VaultDav(m,null,token);
     var config=await Task.Run(()=>VaultReadConfig(legacy?
      ProtectedData.Unprotect(encrypted,null,DataProtectionScope.CurrentUser):VaultDecrypt(encrypted,password),legacy),token);
     token.ThrowIfCancellationRequested();
     vaultPreview=VaultCreatePreview(config,path??"WebDAV 加密备份");
     return path==null?"已校验备份，等待确认恢复":"已校验备份，等待确认恢复："+path;
   }
   default:throw new VaultProblem("未知的保险库操作");
  }
 }

 async Task<bool> VaultCommand(string op,JsonElement m){
  if(op is not ("vaultOptions" or "vaultSnapshot" or "vaultPreviewSnapshot" or "vaultDiscard" or
    "vaultRestore" or "vaultExport" or "vaultImport" or "vaultUpload" or "vaultDownload" or "vaultCancel"))return false;
  if(smoke||quitting||op=="vaultCancel"||vaultCancellation!=null)return true;
  if(!m.TryGetProperty("request",out var id)||id.ValueKind!=JsonValueKind.String||
     !Guid.TryParseExact(id.GetString(),"N",out _))return true;
  string request=id.GetString();
  using var cancel=new CancellationTokenSource();
  vaultCancellation=cancel;
  vaultRequest=request;
  vaultCanCancel=op is "vaultRestore" or "vaultExport" or "vaultImport" or "vaultUpload" or "vaultDownload" or "vaultPreviewSnapshot";
  if(op is "vaultImport" or "vaultDownload" or "vaultPreviewSnapshot")vaultPreview=null;

  var web=view.CoreWebView2;
  void CancelMessage(object sender,CoreWebView2WebMessageReceivedEventArgs args){
   if(!vaultCanCancel||args.Source!="about:blank")return;
   try{
    using var doc=JsonDocument.Parse(args.WebMessageAsJson);
    var value=doc.RootElement;
    if(value.ValueKind!=JsonValueKind.Object||!value.TryGetProperty("op",out var action)||
       action.ValueKind!=JsonValueKind.String||action.GetString()!="vaultCancel"||
       !value.TryGetProperty("request",out var target)||target.ValueKind!=JsonValueKind.String||
       target.GetString()!=request)return;
    cancel.Cancel();
   }catch(JsonException){}
  }
  web.WebMessageReceived+=CancelMessage;
  try{
   Render();
   if(!m.TryGetProperty("generation",out var version)||!version.TryGetInt32(out int requestedGeneration)||requestedGeneration!=generation)
    throw new VaultProblem("当前配置已变化，请重试");
   vaultResult=new(request,"ok",await VaultRun(op,m,cancel.Token));
  }catch(OperationCanceledException){
   if(!cancel.IsCancellationRequested&&op is ("vaultUpload" or "vaultDownload"))
    vaultResult=new(request,"error",op=="vaultUpload"?"WebDAV 超时，远端写入状态未知":"WebDAV 下载超时，原配置未更改");
   else vaultResult=new(request,"cancelled",op=="vaultUpload"?"已取消，远端写入状态可能未知":"已取消，原配置未更改");
  }catch(Exception error){
   string message=error switch{
    VaultProblem safe=>safe.Message,
    CryptographicException=>"密码错误、备份损坏，或该文件不属于当前 Windows 账户",
    JsonException=>"备份数据格式无效",
     HttpRequestException=>op=="vaultUpload"?"WebDAV 连接失败，远端写入状态可能未知":"WebDAV 连接失败",
     InvalidDataException invalid=>invalid.Message,
    IOException=>op=="vaultDownload"?"未能读完 WebDAV 备份":"无法读取或写入文件",
    UnauthorizedAccessException=>"没有读取或写入文件的权限",
    _=>"保险库操作失败，原配置未更改"
   };
   vaultResult=new(request,"error",message);
  }finally{
   web.WebMessageReceived-=CancelMessage;
   vaultCancellation=null;vaultRequest=null;vaultCanCancel=false;
  }
  return true;
 }
}
