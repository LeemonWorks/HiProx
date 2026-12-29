sealed class ResolverCheckFailed(int group):Exception(DnsProbe.Groups[group]+" DNS 复核失败，请检查解析设置或在诊断页修复连接") {
 internal int Group=>group;
}
partial class Pref {
 public ResolverPlan SmartDns {get;set;}=new();
}
sealed class ResolverPlan {
 public bool Enabled{get;set;}
 public int Minutes{get;set;}=30;
 public string[] Candidates{get;set;}=DnsProbe.Defaults.ToArray();
 public string[] Picks{get;set;}=Array.Empty<string>();
 public string Domestic{get;set;}="cn baidu.com qq.com taobao.com jd.com bilibili.com alipay.com";
 internal static readonly string[] Scopes={"direct","default","node"};
 public Dictionary<string,string[]> Networks{get;set;}=new();
 public IEnumerable<string> Suffixes()=>Domestic.Split(new[]{' ', ',', '，','\n','\r'},StringSplitOptions.RemoveEmptyEntries).Select(UserRule.Domain).Distinct();
 internal void Validate(){
  if(Minutes is <5 or >1440||Candidates?.Length!=3||Picks==null||Picks.Length is not (0 or 3)||Domestic==null||Domestic.Length>2048||Networks==null)
   throw new InvalidDataException("请检查 DNS 分组、域名和巡检周期");
  foreach(var raw in Candidates)DnsProbe.Servers(raw);
  if(Picks.Length==3)for(int i=0;i<3;i++)if(!DnsProbe.Servers(Candidates[i]).Contains(Picks[i]))throw new InvalidDataException("所选 DNS 不在候选中");
  if(!Suffixes().Any())throw new InvalidDataException("至少填写一个国内域名后缀");
 }
 internal async Task<bool> RecoverNode(string key,CancellationToken token,Func<string,Task<DnsReading>> test){
  if(!Enabled||Picks.Length!=3)return false;
  var alternatives=DnsProbe.Servers(Candidates[2]).Where(x=>x!=Picks[2]).ToArray();
  var results=await Task.WhenAll(alternatives.Select(test));
  token.ThrowIfCancellationRequested();
  var best=results.Where(r=>r.Error=="").OrderBy(r=>r.Connect+r.Ms).FirstOrDefault();
  if(best==null)return false;
  Picks=(string[])Picks.Clone();
  Picks[2]=best.Server;
  if(!string.IsNullOrEmpty(key)&&(Networks.Count<32||Networks.ContainsKey(key)))Networks[key]=Picks;
  return true;
 }
 // Keep the measured transport for built-in automatic candidates across TUN changes.
 internal static string Effective(string server,bool tun)=>tun||IPAddress.TryParse(server,out _)
  ?Engine.TunResolver(DnsProbe.Format(server)):DnsProbe.Format(server);
 internal static async Task<DnsReading> MeasureDesktop(int group,string server,CancellationToken token){
  var reading=await DnsProbe.Measure(group,Effective(server,false),token);
  return reading with{Server=server};
 }
 internal void Configure(Map cfg,bool tun,bool v6){
  if(!Enabled||Picks.Length!=3)return;
  Validate();
  var active=Picks.Select(server=>Effective(server,tun)).ToArray();
  var policy=new Map();
  foreach(string suffix in Suffixes())policy["+."+suffix]=active[0];
  foreach(string suffix in new[]{"lan","local","home.arpa","localhost","in-addr.arpa","ip6.arpa"})policy["+."+suffix]="system";
  cfg["dns"]=new Map{["enable"]=true,["ipv6"]=v6,["cache-algorithm"]="arc",["enhanced-mode"]=tun?"fake-ip":"redir-host",
   ["default-nameserver"]=new[]{"https://223.5.5.5/dns-query","https://1.1.1.1/dns-query"},
   ["fake-ip-range"]="198.18.0.1/16",["fake-ip-filter"]=new[]{"+.local","+.lan","+.home.arpa","localhost"},
   ["nameserver"]=new[]{active[1]},["nameserver-policy"]=policy,["direct-nameserver"]=new[]{active[0]},
   ["direct-nameserver-follow-policy"]=true,["proxy-server-nameserver"]=new[]{active[2]}};
 }
}
sealed class DnsHistory {
 readonly Queue<DnsReading> recent=new();
 public int Failures;
 public DnsReading Add(DnsReading r){
  if(recent.Count==12)recent.Dequeue();
  recent.Enqueue(r);
  Failures=r.Error==""?0:Failures+1;
  var good=recent.Where(x=>x.Error=="").ToArray();
  var rate=100*good.Length/recent.Count;
  int jitter=good.Length<2?0:(int)good.Skip(1).Zip(good,(x,y)=>Math.Abs(x.Ms-y.Ms)).Average();
  var score=r.Error!=""?0:rate*.30+30.0*300/(300+r.Connect)+20.0*60/(60+r.Ms)+15.0*40/(40+jitter)+
   5.0*100/(100+(good.Length==0?0:good.Average(x=>x.Ms)));
  return r with{Score=Math.Round(score,1),Rate=rate,Jitter=jitter,Failures=Failures};
 }
 internal static string Choose(IEnumerable<DnsReading> readings,string previous,int failures){
  var best=readings.Where(r=>r.Error=="").OrderByDescending(r=>r.Score).FirstOrDefault();
  var old=readings.FirstOrDefault(x=>x.Server==previous);
  if(old!=null&&(old.Error!=""?failures<3:best!=null&&best.Score<old.Score+10))return previous;
  return best?.Server;
 }
}
partial class Shell {
 readonly Dictionary<string,DnsHistory> dnsStats=new();
 readonly CancellationTokenSource dnsShutdown=new();
 DateTime nextDns;
 string dnsStatus="等待首次优选",dnsTime="";
 DnsReading[] dnsRows=Array.Empty<DnsReading>();
 bool dnsRunning,dnsVerified;
 readonly int[] coreFailures=new int[3];
 void DnsCoreStarted(bool verified){
  dnsVerified=verified;
  if(!pref.SmartDns.Enabled)return;
  if(!verified){
   dnsStatus="配置已加载 · 等待复核";
   nextDns=DateTime.UtcNow.AddSeconds(8);
  }
 }
 int networkGeneration;
 object DnsState()=>new{effective=live is {Dead:false}&&pref.SmartDns.Enabled?pref.SmartDns.Picks.Select(server=>ResolverPlan.Effective(server,live.TunOn)).ToArray():null,applied=pref.SmartDns.Enabled&&pref.SmartDns.Picks.Length==3&&live is {Dead:false},verified=dnsVerified&&live is {Dead:false},plan=new{pref.SmartDns.Enabled,pref.SmartDns.Minutes,pref.SmartDns.Candidates,pref.SmartDns.Picks,pref.SmartDns.Domestic},rows=dnsRows,status=dnsStatus,time=dnsTime,running=dnsRunning};
 void DnsNetworkChanged(){
  networkGeneration++;Array.Clear(coreFailures);dnsVerified=false;dnsTime="";if(pref.SmartDns.Enabled)dnsStatus="网络变化 · 等待复核";dnsStats.Clear();dnsRows=Array.Empty<DnsReading>();nextDns=DateTime.UtcNow.AddSeconds(8);
 }
 void DnsTick(){
  if(!smoke&&!quitting&&!readingProfile&&live?.SpeedBusy!=true&&!netChanged&&pref.SmartDns.Enabled&&!dnsRunning&&!busy&&live is {Dead:false}&&DateTime.UtcNow>=nextDns)
   _=RankDns(pref.Copy());
 }
 async Task ConfigureDns(JsonElement m){
  var p=pref.Copy();var plan=p.SmartDns;
  plan.Enabled=m.GetProperty("enabled").GetBoolean();
  if(plan.Enabled){
   plan.Minutes=m.GetProperty("minutes").GetInt32();
   plan.Candidates=JsonSerializer.Deserialize<string[]>(m.GetProperty("candidates").GetRawText());
   plan.Domestic=m.GetProperty("domestic").GetString();
   plan.Picks=Array.Empty<string>();
   plan.Validate();
   await RankDns(p,true);
  }else{
   networkGeneration++;
   if(live is {Dead:false}&&pref.SmartDns.Enabled)await Apply(p);
   else{Store.Save("settings.bin",p);pref=p;}
   dnsVerified=false;dnsStatus="已恢复手动 DNS";Log(dnsStatus);
  }
 }
 async Task RankDns(Pref p,bool manual=false){
  if(dnsRunning){Log("正在优选，请稍候");return;}
  var start=networkGeneration;var original=live;var old=pref;var plan=p.SmartDns;
  var key=networkId;var ct=dnsShutdown.Token;
  var throughCore=original is {TunOn:true,Dead:false};
  dnsRunning=true;dnsStatus="正在验证解析与 HTTPS";nextDns=DateTime.UtcNow.AddMinutes(5);
  try{
   plan.Validate();
   using var slots=new SemaphoreSlim(3);
   var jobs=Enumerable.Range(0,3).SelectMany(i=>DnsProbe.Servers(plan.Candidates[i]).Select(async server=>{
    await slots.WaitAsync(ct);
    try{return throughCore?await original.MeasureResolver(i,server,true,ct):await ResolverPlan.MeasureDesktop(i,server,ct);}
    finally{slots.Release();}
   })).ToArray();
   var results=await Task.WhenAll(jobs);
   if(start!=networkGeneration||old!=pref||original!=live||(original?.TunOn==true)!=throughCore||quitting||(!manual&&busy)){dnsStatus="环境变化，稍后重测";return;}
   DnsHistory History(string group,string s){
    string id=group+" "+s;
    if(!dnsStats.TryGetValue(id,out var history))dnsStats[id]=history=new();
    return history;
   }
   dnsTime=DateTime.Now.ToString("HH:mm:ss");
   dnsRows=results.Select(r=>History(r.Group,r.Server).Add(r)).ToArray();
   var prior=plan.Networks.GetValueOrDefault(key)??(old.SmartDns.Enabled?old.SmartDns.Picks:Array.Empty<string>());
   var choices=new List<string>();bool retry=false;
   foreach(var group in DnsProbe.Groups){
    string previous=prior.ElementAtOrDefault(choices.Count);
    var rows=dnsRows.Where(r=>r.Group==group).ToArray();
    var s=DnsHistory.Choose(rows,previous,History(group,previous).Failures);
    if(s==null)throw new InvalidDataException(group+"组无可用 DNS，保留原配置");
    if(rows.Any(x=>x.Server==s&&x.Error!=""))retry=true;
    choices.Add(s);
   }
   if(retry){dnsVerified=false;dnsStatus="首选异常，保留原配置"+(old.SmartDns.Enabled?"，1 分钟后复核":"，请重新优选");nextDns=DateTime.UtcNow.AddMinutes(1);return;}
   plan.Picks=choices.ToArray();
   if(key!=""){
    if(plan.Networks.Count>=32&&!plan.Networks.ContainsKey(key))plan.Networks.Remove(plan.Networks.Keys.First());
    plan.Networks[key]=plan.Picks;
   }
   async Task CommitDns(){
    if(old!=pref||start!=networkGeneration||quitting)return;
    bool online=live is {Dead:false};
    bool unchanged=old.SmartDns.Enabled&&old.SmartDns.Picks.SequenceEqual(plan.Picks)&&old.SmartDns.Domestic==plan.Domestic;
    if(online&&unchanged){
     try{await VerifyResolvers(live);}
     catch(ResolverCheckFailed ex){
      if(old!=pref||start!=networkGeneration||quitting||original!=live||live.Dead)return;
      dnsVerified=false;
      int i=ex.Group;
      var group=DnsProbe.Groups[i];
      int failures=++coreFailures[i];
      var alternate=dnsRows.Where(r=>r.Group==group&&r.Error==""&&r.Server!=plan.Picks[i]).OrderByDescending(r=>r.Score).FirstOrDefault();
      if(failures<3||alternate==null){
       nextDns=DateTime.UtcNow.AddMinutes(1);
       throw new InvalidDataException(group+"组复核失败 · 保留配置，1 分钟后复测");
      }
      plan.Picks[i]=alternate.Server;
      unchanged=false;
      Log(group+"组连续复核失败，正在验证备用 DNS");
     }
     if(old!=pref||start!=networkGeneration||quitting||original!=live||live.Dead)return;
    }
    if(!online||unchanged){
     if(manual||!unchanged||!plan.Networks.Keys.All(old.SmartDns.Networks.ContainsKey)){
      Store.Save("settings.bin",p);pref=p;if(live!=null)live.Pref=p;
     }
    }else{
     for(int attempt=0;;attempt++){
      try{await Apply(p,verifyDns:true);break;}
      catch(ResolverCheckFailed failed){
       int i=failed.Group;
       var choices=dnsRows.Where(r=>r.Group==DnsProbe.Groups[i]&&r.Error=="").OrderByDescending(x=>x.Score).ToList();
       int index=Array.FindIndex(dnsRows,x=>x.Group==DnsProbe.Groups[i]&&x.Server==plan.Picks[i]);
       if(index>=0)dnsRows[index]=dnsRows[index] with{Error="内核复核失败",Score=0};
       var other=choices.FirstOrDefault(x=>x.Server!=plan.Picks[i]);
       if(attempt>=2||other==null||networkGeneration!=start||old!=pref||quitting)
        throw new InvalidDataException(DnsProbe.Groups[i]+"组内核验证未通过，原配置未变");
       plan.Picks[i]=other.Server;
       Log(DnsProbe.Groups[i]+"组复核异常，验证下一候选");
      }
     }
    }
    Array.Clear(coreFailures);
    dnsVerified=online;
    dnsStatus=!online?"已保存 · 待内核启动后生效":"三组复核通过 · 自动维护中";
    nextDns=DateTime.UtcNow.AddMinutes(plan.Minutes);
    if(manual||!old.SmartDns.Picks.SequenceEqual(plan.Picks))Log("智能 DNS · "+dnsStatus);
   }
   if(manual)await CommitDns();
   else{
    busy=true;
    try{await CommitDns();}finally{busy=false;}
   }
  }catch(Exception e)when(!quitting){
   dnsVerified=false;dnsStatus="未更换 DNS · "+Explain(e);Log(dnsStatus);
  }catch(Exception)when(quitting){}
  finally{dnsRunning=false;if(!quitting)Render();}
 }
 async Task CheckCommonFailure(Engine engine){
  if(!engine.StrategyOnline){Log("本机网络不可用，请先检查网络连接");return;}
  if(!pref.SmartDns.Enabled||pref.SmartDns.Picks.Length!=3){
   Log("请检查节点 DNS、测速地址和本机网络，暂不能判定为节点故障");return;
  }
  int epoch=networkGeneration;
  try{await VerifyResolver(engine,2);}
  catch(ResolverCheckFailed){
   if(quitting||epoch!=networkGeneration||engine!=live||engine.Dead)return;
   dnsVerified=false;
   dnsStatus="节点 DNS 复核失败，正在验证备用";
   var p=pref.Copy();
   var ct=dnsShutdown.Token;
   if(!await p.SmartDns.RecoverNode(networkId,ct,s=>engine.MeasureResolver(2,s,engine.TunOn,ct))){
    dnsStatus="节点 DNS 和备用均未通过，请尝试修复连接";Log(dnsStatus);return;
   }
   if(quitting||epoch!=networkGeneration||engine!=live||engine.Dead)return;
   try{await Apply(p,verifyDns:true);dnsStatus="已切换备用 DNS 并复核线路";Log(dnsStatus);}
   catch{dnsStatus="备用 DNS 或线路复核失败，保留原配置";throw;}
   return;
  }
  Log("节点 DNS 测试域名解析正常，请检查测速地址和线路连接");
 }
 internal static Task VerifyResolvers(Engine e)=>Task.WhenAll(Enumerable.Range(0,ResolverPlan.Scopes.Length).Select(i=>VerifyResolver(e,i)));
 internal static async Task VerifyResolver(Engine e,int group){
  async Task<bool> Fresh(string host){
   try{return (await QueryCore(e,host,ResolverPlan.Scopes[group])).Any(DnsProbe.Public);}
   catch(Exception ex)when(ex is HttpRequestException or OperationCanceledException or JsonException or FormatException or ObjectDisposedException){return false;}
  }
  // One cached hostname must not mask a broken upstream after TUN changes routing.
  var hosts=group==2?DnsProbe.Hosts:new[]{DnsProbe.Hosts[group]};
  for(int attempt=0;attempt<2&&!e.Closed;attempt++){
   var checks=await Task.WhenAll(hosts.Select(Fresh));
   if(checks.Count(ok=>ok)>hosts.Length/2)return;
   if(attempt==0)await Task.Delay(350);
  }
  throw new ResolverCheckFailed(group);
 }
 static async Task<IPAddress[]> QueryCore(Engine e,string host,string scope=null){
  using var limit=new CancellationTokenSource(scope=="node"?2500:6500);
  var path="dns/query?name="+Uri.EscapeDataString(host)+"&type=A";
  if(scope!=null)path+="&hiprox-resolver="+scope+"&fresh=1";
  using var body=JsonDocument.Parse(await e.Api.GetStringAsync(path,limit.Token));
  if(scope!=null&&(!body.RootElement.TryGetProperty("resolver",out var selected)||selected.GetString()!=scope||
   !body.RootElement.TryGetProperty("fresh",out var fresh)||fresh.ValueKind!=JsonValueKind.True))return Array.Empty<IPAddress>();
  if(!body.RootElement.TryGetProperty("Answer",out var answers))return Array.Empty<IPAddress>();
  return answers.EnumerateArray().Where(x=>x.GetProperty("type").GetInt32()==1)
   .Select(x=>IPAddress.Parse(x.GetProperty("data").GetString())).ToArray();
 }
}
