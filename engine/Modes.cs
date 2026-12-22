using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Security.Principal;
partial class Engine {
 public bool PrepareTun;
 public bool TunOn {get;private set;}
 public const string DeviceName="HiProx TUN";
 public static readonly UserRule[] Lan=new[]{"127.0.0.0/8","10.0.0.0/8","192.168.0.0/16","172.16.0.0/12","169.254.0.0/16","::1/128","fc00::/7","fe80::/10"}
  .Select(x=>new UserRule(x.Contains(':')?"IP-CIDR6":"IP-CIDR",x,"DIRECT")).ToArray();
 static readonly string[] GoogleDomains="google.com google.com.hk googleapis.com googleusercontent.com gstatic.com google.co.jp".Split();
 static readonly string[] AiDomains="chatgpt.com openai.com oaistatic.com oaiusercontent.com claude.ai anthropic.com".Split();
 internal static IEnumerable<(UserRule Rule,string Source)> OrderedRules(Pref p){
  foreach(var rule in Lan)yield return (rule,"本地地址");
  if(p.Global||p.DirectMode)yield break;
  for(int i=0;i<p.Rules.Count;i++){
   if(p.Rules[i].Enabled)yield return (p.Rules[i].Normalize(),$"第 {i+1} 条");
  }
  foreach(var set in p.RemoteRuleSets){
   if(!set.Enabled)continue;
   for(int i=0;i<set.Rules.Length;i++)yield return (set.Rules[i],$"远程规则集「{set.Name}」第 {i+1} 条");
  }
  yield return (new("DOMAIN-SUFFIX","cn","DIRECT"),"内置中国域名规则");
  if(p.Google!="")foreach(var domain in GoogleDomains)yield return (new("DOMAIN-SUFFIX",domain,"GOOGLE"),"内置 Google 规则");
  foreach(var domain in AiDomains)yield return (new("DOMAIN-SUFFIX",domain,p.AI!=""?"AI":"MAIN"),"内置 AI 规则");
 }
 public static List<string> BuildRules(Pref p){
  var rules=OrderedRules(p).Select(x=>x.Rule.Compile()).ToList();
  if(p.DirectMode){rules.Add("MATCH,DIRECT");return rules;}
  if(!p.Global)rules.Add("GEOIP,CN,DIRECT");
  rules.Add("MATCH,MAIN");
  return rules;
 }
 internal static Map TunConfig(bool enable,StrategySettings settings=null){
  var tun=new Map{
  ["enable"]=enable,["device"]=DeviceName,["stack"]=settings?.TunStack??"mixed",["auto-route"]=true,
  ["auto-detect-interface"]=true,["strict-route"]=true,["dns-hijack"]=new[]{"any:53","tcp://any:53"}
  };
  if(settings?.Mtu>0)tun["mtu"]=settings.Mtu;
  if(settings?.UdpTimeout>0)tun["udp-timeout"]=settings.UdpTimeout;
  return tun;
 }
 public static bool Admin(){
  using var id=WindowsIdentity.GetCurrent();
  return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
 }
  internal static bool AdapterUp()=>NetworkInterface.GetAllNetworkInterfaces().Any(a=>a.Name==DeviceName&&a.OperationalStatus==OperationalStatus.Up);
  internal static bool Verified(JsonElement doc,bool adapter,bool enable){
   return doc.ValueKind==JsonValueKind.Object&&doc.TryGetProperty("tun",out var t)&&t.ValueKind==JsonValueKind.Object&&
    t.TryGetProperty("enable",out var state)&&state.ValueKind==(enable?JsonValueKind.True:JsonValueKind.False)&&adapter==enable&&
    (!enable||t.TryGetProperty("device",out var device)&&device.ValueKind==JsonValueKind.String&&device.GetString()==DeviceName&&
     t.TryGetProperty("auto-route",out var ar)&&ar.ValueKind==JsonValueKind.True);
 }
 public bool AdapterMissing()=>TunOn&&(!AdapterUp()||ServiceTun&&serviceEnd?.IsCompleted!=false);
 public async Task SetTun(bool enable){
  await ChangeAdapter(enable);
  if(!enable)return;
  try{
   await Shell.VerifyResolver(this,2);
   if(Routes[0].Active is not Line line||!await VerifyTunPath(line))
    throw new InvalidDataException("TUN 主线路复测失败，已取消切换");
   if(!await DesktopPathReady(checkStop.Token))
    throw new InvalidDataException("内核可用，但应用经 TUN 访问测试网站失败，已取消切换");
  }catch{
   try{await ChangeAdapter(false);}catch{Dispose();throw;}
   throw;
  }
 }
 async Task ChangeAdapter(bool enable){
  if(enable&&!PrepareTun)throw new InvalidDataException("当前内核未准备 TUN 配置，请重新启用");
  if(enable&&NetworkInterface.GetAllNetworkInterfaces().Any(a=>(a.Name is DeviceName or "ProxyHelmTun")&&a.OperationalStatus==OperationalStatus.Up))throw new InvalidDataException("虚拟网卡已在使用，请先关闭其他版本的 HiProx 再试。");
   if(ServiceTun){await SetBridge(enable);return;}
   using var timeout=CancellationTokenSource.CreateLinkedTokenSource(checkStop.Token);
   timeout.CancelAfter(10000);
   using var resp=await Api.PatchAsJsonAsync("configs",new{tun=TunConfig(enable,Strategy)},timeout.Token);
  if(!resp.IsSuccessStatusCode)throw new InvalidDataException("内核拒绝修改 TUN · HTTP "+(int)resp.StatusCode);
  if(!enable)TunOn=false;
  for(int i=0;i<20&&!Closed;i++){
    await Task.Delay(180,timeout.Token);
    var doc=await Api.GetFromJsonAsync<JsonElement>("configs",timeout.Token);
   if(Verified(doc,AdapterUp(),enable)){TunOn=enable;return;}
  }
  throw new InvalidDataException(enable?"未确认虚拟网卡启动，请检查权限、驱动和其他 VPN。":"未确认虚拟网卡关闭，请检查网络状态。");
 }
}
partial class Shell {
 readonly bool elevated=Engine.Admin();
 bool connectedNow=>owned||live is {TunOn:true,Dead:false};
 string PathKey=>generation+"-"+(live?.Revision??0)+"-"+owned+"-"+(live?.TunOn??false);
}

