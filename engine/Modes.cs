using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Security.Principal;
partial class Engine {
 public bool PrepareTun;
 public bool TunOn {get;private set;}
 public const string DeviceName="HiProx TUN";
 public static readonly UserRule[] Lan=new[]{"127.0.0.0/8","10.0.0.0/8","192.168.0.0/16","172.16.0.0/12","169.254.0.0/16","::1/128","fc00::/7","fe80::/10"}
  .Select(x=>new UserRule(x.Contains(':')?"IP-CIDR6":"IP-CIDR",x,"DIRECT")).ToArray();
 public static List<string> BuildRules(Pref p){
  var rules=Lan.Select(x=>x.Compile()).ToList();
  if(!p.Global){
   rules.AddRange(p.Rules.Where(x=>x.Enabled).Select(x=>x.Normalize().Compile()));
   rules.Add("DOMAIN-SUFFIX,cn,DIRECT");
   if(p.Google!="")foreach(var domain in "google.com google.com.hk googleapis.com googleusercontent.com gstatic.com google.co.jp".Split())rules.Add("DOMAIN-SUFFIX,"+domain+",GOOGLE");
   foreach(var domain in "chatgpt.com openai.com oaistatic.com oaiusercontent.com claude.ai anthropic.com".Split())rules.Add("DOMAIN-SUFFIX,"+domain+","+(p.AI!=""?"AI":"MAIN"));
   rules.Add("GEOIP,CN,DIRECT");
  }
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
 static bool AdapterUp()=>NetworkInterface.GetAllNetworkInterfaces().Any(a=>a.Name==DeviceName&&a.OperationalStatus==OperationalStatus.Up);
 internal static bool Verified(JsonElement doc,bool adapter,bool enable){
  return doc.TryGetProperty("tun",out var t)&&t.ValueKind==JsonValueKind.Object&&t.TryGetProperty("enable",out var state)&&state.ValueKind==(enable?JsonValueKind.True:JsonValueKind.False)
   &&adapter==enable&&(!enable||t.TryGetProperty("device",out var device)&&device.GetString()==DeviceName&&t.TryGetProperty("auto-route",out var ar)&&ar.ValueKind==JsonValueKind.True);
 }
 public bool AdapterMissing()=>TunOn&&!AdapterUp();
 public async Task SetTun(bool enable){
  if(enable&&(!PrepareTun||!Admin()))throw new InvalidDataException("请退出后以管理员身份运行，再开启 TUN。");
  if(enable&&NetworkInterface.GetAllNetworkInterfaces().Any(a=>(a.Name is DeviceName or "ProxyHelmTun")&&a.OperationalStatus==OperationalStatus.Up))throw new InvalidDataException("虚拟网卡已在使用，请先关闭其他版本的 HiProx 再试。");
  using var resp=await Api.PatchAsJsonAsync("configs",new{tun=TunConfig(enable,Strategy)});
  if(!resp.IsSuccessStatusCode)throw new InvalidDataException("内核拒绝修改 TUN · HTTP "+(int)resp.StatusCode);
  if(!enable)TunOn=false;
  for(int i=0;i<20&&!Closed;i++){
   await Task.Delay(180);
   var doc=await Api.GetFromJsonAsync<JsonElement>("configs");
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

