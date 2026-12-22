using System.Net.NetworkInformation;
using Forms=System.Windows.Forms;
partial class Pref {
 public string DownloadSource {get;set;}="自动";
 public string DownloadUrl {get;set;}="";
 internal void ValidateDownloadSource(){
  DownloadUrl=(DownloadUrl??"").Trim();
  if(DownloadSource!="自动"&&!Engine.DownloadNames.Contains(DownloadSource))
   throw new InvalidDataException("请选择有效的下载测速源");
  if(DownloadSource!="自定义"&&DownloadUrl=="")return;
  if(DownloadUrl.Length>2048||!Uri.TryCreate(DownloadUrl,UriKind.Absolute,out var uri)||
     uri.Scheme!="https"||uri.UserInfo!=""||uri.Fragment!=""||uri.IsLoopback)
   throw new InvalidDataException("自定义测速源须为支持 Range 的 HTTPS 文件地址，不能含登录信息或片段");
 }
 public int SpeedBudgetMiB {get;set;}=8;
 public int ExcellentMs {get;set;}=80;
 public double[] DownloadColors {get;set;}=new double[]{0.3,1,2,5,10};
 internal int[] DelayColors()=>new[]{Math.Min(ExcellentMs,Math.Max(0,Ui.Fast-1)),Ui.Fast,Ui.Good,Ui.Slow};
 internal void SetSpeedOptions(JsonElement message){
  if(message.TryGetProperty("source",out var source))DownloadSource=source.GetString();
  if(message.TryGetProperty("downloadUrl",out var url))DownloadUrl=url.GetString();
  ValidateDownloadSource();
  SpeedBudgetMiB=SpeedBudget.Normalize(message.GetProperty("mib").GetInt32());
  if(message.TryGetProperty("autoBudgetMiB",out var daily)){
   AutoBudgetMiB=daily.GetInt32();
   if(AutoBudgetMiB is <1 or >102400)throw new InvalidDataException("每日自动测速预算应在 1 到 102400 MiB 之间");
  }
  if(message.TryGetProperty("autoCandidates",out var candidates))AutoCandidates=candidates.GetBoolean();
  if(message.TryGetProperty("latencyColors",out var latency)){
   var a=latency.Deserialize<int[]>();
   if(a?.Length!=4||a[0]<=0||a[0]>=a[1])throw new InvalidDataException("延迟分档需要按正整数递增");
   ExcellentMs=a[0];Ui.Fast=a[1];Ui.Good=a[2];Ui.Slow=a[3];Ui.Validate();
  }
  if(message.TryGetProperty("downloadColors",out var download)){
   var a=download.Deserialize<double[]>();
   if(a?.Length!=5||a.Any(x=>!double.IsFinite(x)||x<=0)||a.Zip(a.Skip(1)).Any(p=>p.First>=p.Second))
    throw new InvalidDataException("下载速度分档需要按正数递增");
   DownloadColors=a;
  }
 }
}
partial class Shell {
 string diagnosis="";
 void InstallLineTray(){
  var summary=new Forms.ToolStripMenuItem("未接管"){Enabled=false};
  tray.ContextMenuStrip.Items.Insert(0,summary);
  var quick=new Forms.ToolStripMenuItem("快速检测主线路");
  quick.Click+=(_,_)=>{
   if(!busy&&live is {Dead:false,SpeedBusy:false} engine&&engine.Routes.FirstOrDefault()?.Active is Line current)
    StartBenchmark(engine,current,"standard");
  };
  tray.ContextMenuStrip.Items.Insert(1,quick);
  tray.ContextMenuStrip.Opening+=(_,_)=>{
   quick.Enabled=false;
   if(live is not {Dead:false} e){summary.Text="未接管 · 内核未运行";return;}
   var active=e.Routes.FirstOrDefault()?.Active;
   quick.Enabled=active!=null&&!busy&&!e.SpeedBusy;
   var line=pref.Ui.Private?"隐私模式":active?.Name??"暂无线路";
   if(line.Length>22)line=line[..22]+"…";
   summary.Text=(e.TunOn?"TUN":owned?"系统代理":"未接管")+(pref.DirectMode?" · 直连":pref.Global?" · 全局 · ":" · 规则 · ")+line.Replace("&","&&");
   if(active!=null&&!pref.Ui.Private){
    summary.Text+=" · "+CurrentDelayLabel(active);
    if(e.FreshSpeed(active) is double speed)summary.Text+=speed<.001?" · 实测 ＜0.001 MB/s":$" · 实测 {speed:0.###} MB/s";
   }
  };
  var menu=new Forms.ToolStripMenuItem("切换主线路");
  tray.ContextMenuStrip.Items.Insert(2,menu);
  menu.DropDownItems.Add("等待内核");
  menu.DropDownOpening+=(_,_)=>{
   while(menu.DropDownItems.Count>0)menu.DropDownItems[0].Dispose();
   var e=live;
   if(e==null||busy||e.Dead){menu.DropDownItems.Add("线路暂不可用").Enabled=false;return;}
   foreach(var l in e.Routes[0].Pool.Where(x=>!x.Excluded&&!x.IsNotice).OrderByDescending(x=>x==e.Routes[0].Active)
    .ThenByDescending(x=>pref.Favorites.Contains(Key(x))).ThenByDescending(x=>x.Merit).Take(15)){
    var item=new Forms.ToolStripMenuItem((pref.Ui.Private?l.Id:l.Name.Replace("&","&&"))+" · "+CurrentDelayLabel(l)){Checked=l==e.Routes[0].Active};
    item.Click+=(_,_)=>Work(async()=>{
     if(live!=e)return;
     await e.Manual(l,false);e.Remember(pref);Store.Save("settings.bin",pref);
     Log("托盘选择主线路 · "+l.Name);
    });
    menu.DropDownItems.Add(item);
   }
   menu.DropDownItems.Add("更多线路…",null,(_,_)=>Open());
  };
 }
 async Task NetworkAudit(){
  var e=live;
  var result=new List<string>{DateTime.Now.ToString("HH:mm:ss")+" · "+networkLabel,
    NetworkInterface.GetIsNetworkAvailable()?"本机有活动网络接口":"网络已断开，请先检查网卡",
    e==null||e.Dead?"内核未运行，跳过代理对照":$"内核已运行 · {e.Port} · "+(e.TunOn?"TUN":ProxyState.Own(e.Port)?"系统代理":"未接管")};
  using var limit=CancellationTokenSource.CreateLinkedTokenSource(dnsShutdown.Token);
  limit.CancelAfter(18000);
  async Task<string> Resolver(string name,Func<Task<IPAddress[]>> lookup){
   try{
    var ips=(await lookup().WaitAsync(limit.Token)).Where(DnsProbe.Public).ToArray();
    result.Add(name+" · "+(ips.Length==0?"无可比公网地址":string.Join(" / ",ips.Select(x=>x.ToString()))));
    return ips.FirstOrDefault()?.ToString();
   }catch(Exception error){result.Add(name+" · 未取得结果 "+error.GetType().Name);return null;}
  }
  if(e?.TunOn!=true&&Engine.AdapterUp())result.Add("TUN 未开启但同名网卡仍活动，请检查是否有其他 HiProx 实例");
  if(e==null||e.Dead){
   try{Engine.CheckLocalPort(pref.Strategy.Port,null);}
   catch(InvalidDataException ex){result.Add(ex.Message);}
  }else if(pref.SmartDns.Enabled&&pref.SmartDns.Picks.Length==3){
   try{await VerifyResolver(e,2);result.Add("节点 DNS · 测试域名可解析");}
   catch(ResolverCheckFailed){result.Add("节点 DNS · 复核未通过，建议修复连接后复测");}
  }
  const string host="whoami.akamai.net";
  string sys=await Resolver("系统递归出口",()=>Dns.GetHostAddressesAsync(host,limit.Token));
  if(e is {Dead:false}){
   string core=await Resolver("内核递归出口",()=>QueryCore(e,host));
   string desired=pref.SmartDns.Enabled?pref.SmartDns.Picks.ElementAtOrDefault(1):pref.Strategy.NameServers().FirstOrDefault();
   string target=desired==null?null:await Resolver("首选递归出口",async()=>new[]{await DnsProbe.Resolve(desired,host,limit.Token)});
   result.Add(core==null||target==null||sys==null?"DNS 泄露风险 · 对照不足，检查是否启用内核 DNS 或 TUN":
    core==target&&sys!=core?"DNS 泄露风险 · 系统与内核出口不同，应用自行解析可能绕行":
    core==sys&&core!=target?"DNS 泄露风险 · 内核与系统一致，偏离首选。检查分流和运营商转发":
    core==target?"本轮出口一致，仍无法覆盖浏览器自带 DoH":"出口存在差异，可能为递归集群轮换，建议复测");
   using var http=new HttpClient(new HttpClientHandler{Proxy=new WebProxy("http://127.0.0.1:"+e.Port),AllowAutoRedirect=false,UseCookies=false});
   foreach(string h in DnsProbe.Hosts.Take(2)){
    var r=await SiteProbe.Read(http,h,limit.Token);
    result.Add(h+" · 混合端口 "+r.State+(r.Ms>0?" "+r.Ms+" ms":"，建议检查命中规则与线路"));
   }
  }
  var tests=dnsRows.Where(x=>x.Error=="").ToArray();
  if(tests.Length>0){
   double dns=tests.Average(x=>x.Ms),tls=tests.Average(x=>x.Connect);
   result.Add($"最近候选均值 · DNS {dns:F0} ms · TCP + TLS {tls:F0} ms");
   result.Add(dns>tls?"解析用时占比较高，建议重新优选 DNS":"连接阶段占比较高，可在网站面板比较不同线路");
  }else result.Add("尚无可用 DNS 样本，可先运行智能 DNS 优选");
  diagnosis=string.Join("\n",result);Log("综合诊断完成 · 在网络诊断中查看结果");
 }
}
