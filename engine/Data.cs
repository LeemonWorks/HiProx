global using System;
global using System.IO;
global using System.Linq;
global using System.Collections.Generic;
global using System.Diagnostics;
global using System.Threading;
global using System.Threading.Tasks;
global using System.Net;
global using System.Net.Http;
global using System.Text;
global using System.Text.Json;
global using System.Text.RegularExpressions;
global using System.Security.Cryptography;
global using Map=System.Collections.Generic.Dictionary<string,object>;
using YamlDotNet.Serialization;
using System.Runtime.InteropServices;
using Microsoft.Win32;

record Source(string Name,string Url,string Body,DateTime Updated){ public int Hours{get;init;}=24;
 public double? RemainingPercent {get;init;}
 public DateTimeOffset? Expires {get;init;}
 public string Usage {get;init;}="";
 public string Remark {get;init;}="";
}
class Pref { public bool CheckUpdates {get;set;}
 public DesktopPrefs Ui {get;set;}=new();
  public StrategySettings Strategy {get;set;}=new();
 public List<Source> Sources {get;set;}=new();
  public List<string> Exclude {get;set;}=new();
 public List<string> Favorites {get;set;}=new();
 public string Keywords {get;set;}="";
 public string Region {get;set;}="";
 public string Google {get;set;}="";
 public string AI {get;set;}="";
 public List<UserRule> Rules {get;set;}=new();
 public bool Global {get;set;}
 public bool Strict {get;set;}
 public bool Auto {get;set;}=true;
 public bool Connect {get;set;}
 public string ManualPrimary {get;set;}="";
 public string Last {get;set;}="";
 public Dictionary<string,string> Selections {get;set;}=new();
 public string Backup2 {get;set;}="";
 public string Backup {get;set;}="";
 public bool ReferenceCheck {get;set;}
 public List<string> SiteHosts {get;set;}=SiteProbe.Catalog.Keys.ToList();
 public int SiteSeconds {get;set;}=30;
 public int MonitorSeconds {get;set;}
 public int Parallel {get;set;}=12;
 public int TimeoutSeconds {get;set;}=3;
 public bool NotifyExit {get;set;}=true;
 public bool WarnUsage {get;set;}=true;
 public bool Compact {get;set;}
 public int Interval {get;set;}=15;
  public Pref Copy()=>JsonSerializer.Deserialize<Pref>(JsonSerializer.Serialize(this));
}
sealed record StrategySettings {
 public string Mode {get;init;}="stable";
 public int CooldownMinutes {get;init;}=15;
 public int ProtectionMinutes {get;init;}=10;
 public int RecoverySuccesses {get;init;}=5;
 public bool SameRegion {get;init;}
 public bool StopOnExhaustion {get;init;}
 public int DownloadMinutes {get;init;}
 public int BackgroundParallel {get;init;}=4;
 public bool TcpConcurrent {get;init;}=true;
 public bool IPv6 {get;init;}=true;
 public int KeepAliveIdle {get;init;}
 public string NodeDns {get;init;}="";
 public string TunStack {get;init;}="mixed";
 public int Mtu {get;init;}
 public int UdpTimeout {get;init;}
 internal bool RequiresReload(StrategySettings old)=>Dns!=old.Dns||NodeDns!=old.NodeDns||
  KeepAliveSeconds!=old.KeepAliveSeconds||KeepAliveIdle!=old.KeepAliveIdle||TcpConcurrent!=old.TcpConcurrent||
  IPv6!=old.IPv6||TunStack!=old.TunStack||Mtu!=old.Mtu||UdpTimeout!=old.UdpTimeout;
 public int KeepAliveSeconds {get;init;}
 public string AlternateUrl {get;init;}="";
 public int MainTimeoutSeconds {get;init;}=8;
 public int FailoverFailures {get;init;}=3;
 public int Backup1Seconds {get;init;}=30;
 public int Backup2Seconds {get;init;}=60;
 public int OrdinarySeconds {get;init;}=600;
 public string TestUrl {get;init;}="";
 public string Dns {get;init;}="";
  public int Port {get;init;}
  internal static void ValidatePort(int port){
   if(port!=0&&(port<1024||port>65535))throw new InvalidDataException("本地混合端口须在 1024–65535 之间，或选择自动分配");
  }

 internal string[] NameServers(bool node=false)=>((node?NodeDns:Dns)??"").Split(new[]{',','，',' ','\t','\r','\n'},StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);

 internal StrategySettings Validate(){
  static void Range(int value,int min,int max,string label){
   if(value<min||value>max)throw new InvalidDataException($"{label}须在 {min}–{max} 之间");
  }
  static bool WebAddress(string value,bool httpsOnly)=>(value.StartsWith("https://",StringComparison.OrdinalIgnoreCase)
    ||!httpsOnly&&value.StartsWith("http://",StringComparison.OrdinalIgnoreCase))
   &&Uri.TryCreate(value,UriKind.Absolute,out var url)
   &&(url.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)
   &&url.UserInfo==""&&!value.Any(char.IsWhiteSpace)&&!value.Contains('#')&&!value.Contains('\\');

  if(Mode is not ("manual" or "stable" or "performance"))throw new InvalidDataException("无效的线路策略");
  Range(MainTimeoutSeconds,1,8,"主线路超时（秒）");
  Range(FailoverFailures,1,10,"连续失败次数");
  Range(Backup1Seconds,5,80,"第一备用周期（秒）");
  Range(Backup2Seconds,5,80,"第二备用周期（秒）");
  if(Backup2Seconds<Backup1Seconds)throw new InvalidDataException("第二备用周期不能短于第一备用");
  Range(OrdinarySeconds,10,3600,"普通线路周期（秒）");
   ValidatePort(Port);
  Range(CooldownMinutes,0,120,"冷却时间");
  Range(ProtectionMinutes,0,120,"保护时间");
  Range(RecoverySuccesses,1,10,"恢复成功次数");
  if(DownloadMinutes is not (0 or 60 or 180 or 360))throw new InvalidDataException("下载测速间隔无效");
  Range(BackgroundParallel,1,12,"后台并发");
  if(KeepAliveSeconds!=0)Range(KeepAliveSeconds,15,600,"保活间隔");
  var alternate=(AlternateUrl??"").Trim();
  if(alternate.Length>2048||alternate!=""&&!WebAddress(alternate,false))throw new InvalidDataException("备用测速地址无效");
  var test=(TestUrl??"").Trim();
  if(test.Length>2048||test!=""&&!WebAddress(test,false))
   throw new InvalidDataException("测速地址须为有效的 HTTP(S) URL，不能含凭据或片段");
  if(KeepAliveIdle!=0)Range(KeepAliveIdle,15,3600,"保活空闲时间");
  if(Mtu!=0)Range(Mtu,1280,9000,"TUN MTU");
  if(UdpTimeout!=0)Range(UdpTimeout,10,600,"UDP 超时");
  if(TunStack is not ("mixed" or "system" or "gvisor"))throw new InvalidDataException("无效的 TUN 协议栈");
  string NormalizeDns(bool node){
   var dns=NameServers(node).Distinct(StringComparer.Ordinal).ToArray();
  if(dns.Length>4||dns.Any(x=>x.Length>512||!IPAddress.TryParse(x,out _)&&!WebAddress(x,true)))
   throw new InvalidDataException("DNS 最多填写 4 个 IP 地址或 HTTPS DoH URL");
   return string.Join(", ",dns);
  }
  return this with {AlternateUrl=alternate,TestUrl=test,Dns=NormalizeDns(false),NodeDns=NormalizeDns(true)};
 }
}
static class Store {
 public static string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"HiProx","data");
 public static string FileOf(string name)=>Path.Combine(Root,name);
 public static void Save<T>(string name,T data){
  Directory.CreateDirectory(Root);
  var path=FileOf(name);
  File.WriteAllBytes(path+".tmp",ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(data),null,DataProtectionScope.CurrentUser));
  File.Move(path+".tmp",path,true);
 }
 public static T Load<T>(string name) where T:new()=> File.Exists(FileOf(name))?JsonSerializer.Deserialize<T>(ProtectedData.Unprotect(File.ReadAllBytes(FileOf(name)),null,DataProtectionScope.CurrentUser)):new();
 public static Dictionary<object,object> Parse(string s){
  if(s.Length>8000000) throw new InvalidDataException("订阅超过 8 MB");
  try{return new DeserializerBuilder().WithAttemptingUnquotedStringTypeDeserialization().Build().Deserialize<Dictionary<object,object>>(s)??throw new Exception();}
  catch{throw new InvalidDataException("需要 Clash YAML 配置，无法读取此内容");}
 }
 public static List<Source> Local(){
  string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"io.github.clash-verge-rev.clash-verge-rev");
  var p=Parse(File.ReadAllText(Path.Combine(dir,"profiles.yaml")));
  var list=new List<Source>();
  foreach(var item in ((List<object>)p["items"]).OfType<Dictionary<object,object>>().OrderByDescending(x=>Equals(x.GetValueOrDefault("uid"),p["current"]))){
   if(item["type"].ToString()!="remote")continue;
   string f=Path.Combine(dir,"profiles",Path.GetFileName(item["file"].ToString()));
   if(File.Exists(f))list.Add(new("Verge "+(list.Count+1),item.GetValueOrDefault("url")?.ToString()??"",File.ReadAllText(f),DateTime.UtcNow));
  }
  if(list.Count==0) throw new InvalidDataException("未找到本机已缓存的订阅");
  return list;
 }
 public static async Task<Source> Fetch(string url,string name){
  if(!Uri.TryCreate(url,UriKind.Absolute,out var uri)||uri.Scheme!="https")throw new InvalidDataException("请使用 HTTPS 订阅地址");
  using var client=new HttpClient(){Timeout=TimeSpan.FromSeconds(22),MaxResponseContentBufferSize=8000000};
  client.DefaultRequestHeaders.UserAgent.ParseAdd("clash-verge/2.5.10");
  using var resp=await client.GetAsync(uri);
  if(!resp.IsSuccessStatusCode)throw new InvalidDataException("订阅返回 HTTP "+(int)resp.StatusCode);
  string header=resp.Headers.TryGetValues("Subscription-Userinfo",out var info)?string.Join(";",info):"";
  string usage=SubscriptionUsage.Describe(header,out var remaining,out var expires);
  return new(name,url,await resp.Content.ReadAsStringAsync(),DateTime.UtcNow){Usage=usage,RemainingPercent=remaining,Expires=expires};
 }
}
class Line {
 public readonly BenchReading Bench=new();
 public string Id,Name,Region,Type,Source,Signature;
 public int SourceIndex;
 public bool IsNotice=>Regex.IsMatch(Name??"","流量|重置|到期|更新订阅|剩余|过期|官网");
 public Map Def;
  public Quality Q=new();
 public StabilityRecord Track=new();
 public int Merit=>Track.Score??Q.Score;
 public bool Available(DateTime now)=>Q.Ready(now)&&Track.Recovered(now);
  public DateTime Due;
  internal int ProbeEpoch;
 public bool Filtered,Testing;
 public string Entry,Exit,Duplicate;
 public bool Excluded=>Filtered||Duplicate!=null;
 public int Diversity(Line primary){
  if(primary==null)return 0;
  return (Entry!=null&&Entry==primary.Entry?1:0)+(Exit!=null&&Exit==primary.Exit?2:0);
 }
 public static readonly Dictionary<string,string> Areas=new(){
 {"香港",@"香港|🇭🇰|Hong[ -]?Kong|\bHKT?(?=\d|\b)"},{"日本",@"日本|🇯🇵|Japan|东京|\bJP(?=\d|\b)"},{"美国",@"美国|美國|🇺🇸|\bUSA?(?=\d|\b)|United States"},{"新加坡",@"新加坡|狮城|🇸🇬|Singapore|\bSG(?=\d|\b)"},{"台湾",@"台湾|台灣|臺灣|🇹🇼|Taiwan|\bTW(?=\d|\b)"},{"韩国",@"韩国|韓國|🇰🇷|Korea|\bKR(?=\d|\b)"},{"英国",@"英国|🇬🇧|London|\bUK\b"},{"马来西亚","马来西亚|🇲🇾|Malaysia"},{"越南","越南|🇻🇳|Vietnam"},{"德国","德国|🇩🇪|Germany"},{"加拿大","加拿大|🇨🇦|Canada"},{"法国","法国|🇫🇷|France"},{"澳大利亚","澳大利亚|澳洲|🇦🇺|Australia"}};
 public static List<Line> Build(Pref pref){
  var lines=new List<Line>();
  var seen=new HashSet<string>();
  var keys=pref.Keywords.Split(new[]{',','，','\n'},StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
  int n=0;
  for(int sourceIndex=0;sourceIndex<pref.Sources.Count;sourceIndex++){
   var sub=pref.Sources[sourceIndex];
   var doc=Store.Parse(sub.Body);
   if(doc.GetValueOrDefault("proxies") is not List<object> nodes || nodes.Count==0)throw new InvalidDataException(sub.Name+" 没有 proxies 节点");
   foreach(var raw in nodes.OfType<Dictionary<object,object>>()){
    if(++n>3000)throw new InvalidDataException("节点总数超过 3000");
    var d=raw.ToDictionary(k=>k.Key.ToString(),k=>k.Value);
    if(!d.ContainsKey("server")||!d.ContainsKey("type")||!d.ContainsKey("name"))throw new InvalidDataException("节点缺少服务器、类型或名称");
    string name=d["name"].ToString(),type=d["type"].ToString().ToLowerInvariant();
    if(d.ContainsKey("dialer-proxy")||d.ContainsKey("interface-name")||d.ContainsKey("private-key-file")||d.ContainsKey("certificate")||d.ContainsKey("ca"))throw new InvalidDataException("不支持依赖其他节点或本地文件的配置");
    d.Remove("name");
    string signature=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(d.OrderBy(k=>k.Key))));
    string id="L"+n;
    d["name"]=id;
    // A separate timeout lets sing-quic share the pending handshake across callers.
    if(type=="hysteria2")d.TryAdd("handshake-timeout",10);
    lines.Add(new(){Name=name,Source=sub.Name,SourceIndex=sourceIndex,Entry=d["server"]+"|"+d.GetValueOrDefault("port"),Type=type,Signature=signature,Def=d,Id=id,Region=Areas.FirstOrDefault(x=>Regex.IsMatch(name,x.Value,RegexOptions.IgnoreCase)).Key??"其他"});
   }
  }
  var blocked=lines.Where(x=>pref.Exclude.Contains("地区/"+x.Region)).Select(x=>x.Signature).ToHashSet();
  foreach(var l in lines){
   l.Filtered=blocked.Contains(l.Signature)||pref.Exclude.Contains("协议/"+l.Type)||pref.Exclude.Contains("节点/"+l.Source+"/"+l.Name)||keys.Any(k=>l.Name.Contains(k,StringComparison.OrdinalIgnoreCase))||
   (pref.Exclude.Contains("提示信息")&&l.IsNotice)||
   (pref.Exclude.Contains("重复节点")&&!seen.Add(l.Signature));
  }
  return lines;
 }
}
class ProxyState {
 public string Our {get;set;}
 public int? Enabled {get;set;}
 public string Previous {get;set;}
 const string PathKey=@"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
 [DllImport("wininet.dll")]static extern bool InternetSetOption(IntPtr h,int op,IntPtr data,int len);
 static void Notify(){InternetSetOption(IntPtr.Zero,39,IntPtr.Zero,0);InternetSetOption(IntPtr.Zero,37,IntPtr.Zero,0);}
 public static bool Own(int port){
  using var k=Registry.CurrentUser.OpenSubKey(PathKey);
  return Equals(k.GetValue("ProxyEnable"),1)&&Equals(k.GetValue("ProxyServer"),"127.0.0.1:"+port);
 }
  public static void Change(int old,int port){
   var s=Store.Load<ProxyState>("restore.bin");
   if(s.Our!="127.0.0.1:"+old||!Own(old))throw new InvalidDataException("系统代理已由其他程序修改");
   using var k=Registry.CurrentUser.OpenSubKey(PathKey,true);
   string previousAddress=s.Our;
   s.Our="127.0.0.1:"+port;
   Store.Save("restore.bin",s);
   try{k.SetValue("ProxyServer",s.Our);}
   catch(Exception error){
    s.Our=previousAddress;
    try{Store.Save("restore.bin",s);}
    catch(Exception recovery){
     throw new InvalidDataException("系统代理切换失败，恢复记录未能写回",new AggregateException(error,recovery));
    }
    throw;
   }
   Notify();
 }
 public static void Enable(int port){
  using var k=Registry.CurrentUser.OpenSubKey(PathKey,true);
  if(k.GetValue("AutoConfigURL") is string pac&&pac.Length>0)throw new InvalidDataException("系统正在使用 PAC，请先关闭 PAC");
  var state=new ProxyState{Our="127.0.0.1:"+port,Enabled=k.GetValue("ProxyEnable") as int?,Previous=k.GetValue("ProxyServer") as string};
  Store.Save("restore.bin",state);
  k.SetValue("ProxyServer",state.Our);k.SetValue("ProxyEnable",1);Notify();
 }
 public static void Restore(){
  var s=Store.Load<ProxyState>("restore.bin");
  if(s.Our==null)return;
  using var k=Registry.CurrentUser.OpenSubKey(PathKey,true);
  if(Equals(k.GetValue("ProxyServer"),s.Our)){
   if(Equals(k.GetValue("ProxyEnable"),1)){
    if(s.Enabled.HasValue)k.SetValue("ProxyEnable",s.Enabled.Value);else k.DeleteValue("ProxyEnable",false);
   }
   if(s.Previous!=null)k.SetValue("ProxyServer",s.Previous);else k.DeleteValue("ProxyServer",false);
   Notify();
  }
  File.Delete(Store.FileOf("restore.bin"));
 }
}

