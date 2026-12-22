using System.Net.Sockets;
using System.Net.Http.Json;
class Smoke {
 static void Check(bool condition,string message){
  if(!condition)throw new Exception(message);
 }
 static async Task Reject(Task action,string reason){
  try{await action;}
  catch(InvalidDataException e) when(e.Message.Contains(reason)){return;}
  throw new Exception("expected rejection: "+reason);
 }
 sealed class SlowBody(int delay):MemoryStream(new byte[256*1024]){
  public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default){
   if(Position>0)await Task.Delay(delay,ct);
   return await base.ReadAsync(buffer[..Math.Min(buffer.Length,8192)],ct);
  }
 }
 sealed class FixtureApi:HttpMessageHandler{
  readonly Dictionary<string,string> urls=new();
  public Dictionary<string,int> Delay=new(), Probes=new();
  public Dictionary<string,string> Selected=new();
  public Func<string,Uri,HttpResponseMessage> DelayReply;
  public bool LoseReadback;
  public int Switches;
  public string Blocked;
  public TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
  protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken){
   var path=request.RequestUri.AbsolutePath.Split('/');
   string id=path[2];
   if(path.Length==4&&path[3]=="delay"){
     urls[id]=Uri.UnescapeDataString(request.RequestUri.Query.Split("&url=")[1]);
     Probes[id]=Probes.GetValueOrDefault(id)+1;
     if(id==Blocked)await Release.Task.WaitAsync(cancellationToken);
     var reply=DelayReply?.Invoke(id,request.RequestUri);
     if(reply!=null)return reply;
     int ms=request.RequestUri.Query.Contains("fail-target")?0:Delay[id];
     return ms>0?new(HttpStatusCode.OK){Content=JsonContent.Create(new{delay=ms})}:
      new(HttpStatusCode.ServiceUnavailable){Content=JsonContent.Create(new{message="An error occurred in the delay test"})};
   }
   if(request.Method==HttpMethod.Get&&urls.TryGetValue(id,out var url))
    return new(HttpStatusCode.OK){Content=JsonContent.Create(new{extra=new Map{[url]=new{alive=true}}})};
   if(request.Method==HttpMethod.Put){
    var body=await request.Content.ReadFromJsonAsync<JsonElement>(cancellationToken:cancellationToken);
    Switches++;
    Selected[id]=body.GetProperty("name").GetString();
    return new(HttpStatusCode.NoContent);
   }
    if(LoseReadback){
     LoseReadback=false;
     return new(HttpStatusCode.ServiceUnavailable);
    }
    return new(HttpStatusCode.OK){Content=JsonContent.Create(new{now=Selected[id]})};
  }
 }
 static Engine FixtureEngine(Pref p,Action<string> log,FixtureApi api,Func<DateTime> now=null,Func<Line,double?> speed=null)=>new(p,log,speed){
  Api=new HttpClient(api){BaseAddress=new Uri("http://fixture.invalid/")},
  TestUrl="http://first.invalid/delay",Alternate="http://second.invalid/delay",
  UtcNow=now??(()=>DateTime.UtcNow),NetworkAvailable=()=>true
 };
 static void QualityFixture(){
  var q=new Quality();var recent=new Quality();var now=DateTime.UtcNow;
  var measurements=Enumerable.Range(1,45).Select(i=>i%5==0?-1:i).ToArray();
  foreach(int ms in measurements)q.Add(ms,now);
  foreach(int ms in measurements.TakeLast(20))recent.Add(ms,now);
  var history=q.History;
  Check(history.SequenceEqual(measurements.TakeLast(40).Select(ms=>Math.Max(0,ms))),"wrong history window or failure sample");
   history[0]=999;
   Check(q.History[0]==6&&q.Score==recent.Score&&q.Failures==1,"history changed score or internal state");
   var active=new Quality();
   active.Add(42,now);
   active.SetManualMedian(0,now.AddSeconds(1));
   Check(active.DisplayMs==0&&active.LastMs==42&&active.Failures==0&&active.SampleCount==1,"diagnostic altered route evidence");
   Check(active.Ready(now.AddSeconds(90))&&!active.Ready(now.AddSeconds(91)),"health freshness changed");
 }
 static void PolicyFixture(){
  var now=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);
  var policy=new Policy();
  var main=new Quality();var fast=new Quality();var standby=new Quality();
  var nodes=new Dictionary<string,Quality>{{"main",main},{"fast",fast},{"standby",standby}};
  for(int minute=0;minute<=12;minute++){
   now=now.AddMinutes(1);
   main.Add(3000,now);fast.Add(20,now);standby.Add(900,now);
   Check(fast.Score>main.Score&&policy.Pick("main",nodes,now)=="main","sustained high latency changed active line");
  }
  Check(policy.Pick(null,nodes,now)=="fast","initial choice did not select the highest score");
  for(int i=0;i<3;i++)main.Add(0,now);
  Check(policy.Pick("main",nodes,now)=="main","single-target failures changed active line");

  for(int i=1;i<=3;i++){
   now=now.AddSeconds(1);
    main.Add(0,now,true);
   string expected=i<3?"main":"fast";
   Check(policy.Pick("main",nodes,now)==expected,"wrong choice at failure count "+i);
  }

  for(int minute=0;minute<24;minute++){
   now=now.AddMinutes(1);
   main.Add(1,now);fast.Add(900,now);
   Check(policy.Pick("fast",nodes,now)=="fast","recovered former primary replaced the active line");
  }
  Check(main.Ready(now)&&main.Score>fast.Score,"recovered former primary was not a better candidate");

  for(int i=1;i<=3;i++){
   now=now.AddSeconds(1);
    main.Add(0,now,true);fast.Add(0,now,true);standby.Add(0,now,true);
   Check(policy.Pick("fast",nodes,now)=="fast","all lines down changed the active line");
  }
  Check(policy.Pick(null,nodes,now)==null,"all lines down produced an initial choice");
 }
 static async Task ManualFixture(Action<string> log){
  var p=new Pref{Region="香港",Google="美国",Keywords="excluded",Sources={new("fixture","","""
   proxies:
    - {name: HK main, type: http, server: 127.0.0.1, port: 20101}
    - {name: HK preferred, type: http, server: 127.0.0.1, port: 20102}
    - {name: HK fast, type: http, server: 127.0.0.1, port: 20103}
    - {name: US split, type: http, server: 127.0.0.1, port: 20104}
    - {name: HK alias, type: http, server: 127.0.0.1, port: 20101}
    - {name: HK excluded, type: http, server: 127.0.0.1, port: 20106}
   """,DateTime.UtcNow)}};
  var api=new FixtureApi();
   using var e=FixtureEngine(p,log,api);
  var r=e.Routes[0];var split=e.Routes[1];
  var main=e.Lines[0];var preferred=e.Lines[1];var fast=e.Lines[2];var outside=e.Lines[3];
  (api.Delay[main.Id],api.Delay[preferred.Id],api.Delay[fast.Id],api.Delay[outside.Id])=(3000,900,20,10);
  var saved=p.Copy();saved.Last=main.Signature;saved.Backup=preferred.Signature;
  var restartApi=new FixtureApi();
   using(var restarted=FixtureEngine(saved,log,restartApi)){
   foreach(var line in restarted.Lines)restartApi.Delay[line.Id]=line.Signature==saved.Last?3000:20;
   await restarted.Warm();
   Check(restarted.Routes[0].Active?.Signature==saved.Last&&restarted.Routes[0].PreferredBackup?.Signature==saved.Backup,"restart lost slower active or backup");
   log("restart retention PASS");
  }
  // The displayed order must survive a score reversal and drive promotion.
   var mock=new FixtureApi();
   using(var sticky=FixtureEngine(p.Copy(),log,mock)){
   var route=sticky.Routes[0];
   var a=sticky.Lines[0];var b=sticky.Lines[1];var c=sticky.Lines[2];
   mock.Delay[a.Id]=50;mock.Delay[b.Id]=20;mock.Delay[c.Id]=200;
   await sticky.Manual(a,false,pin:true);await sticky.Probe(b);await sticky.Probe(c);
   Check(route.Backups.SequenceEqual(new[]{b,c}),"initial backup order");
    for(int i=0;i<21;i++){b.Q.Add(800,DateTime.UtcNow);c.Q.Add(10,DateTime.UtcNow);}
    Check(c.Q.Score>b.Q.Score&&route.Backups.SequenceEqual(new[]{b,c}),"backup order churned on latency");
    sticky.ResumeAuto();
    var refreshedPref=p.Copy();
    sticky.Remember(refreshedPref);
    var refreshedApi=new FixtureApi();
    using(var refreshed=FixtureEngine(refreshedPref,log,refreshedApi)){
     foreach(var line in refreshed.Lines)refreshedApi.Delay[line.Id]=line.Signature==b.Signature?800:20;
     await refreshed.Warm();
     var restored=refreshed.Routes[0];
     Check(restored.Active.Signature==a.Signature&&restored.Backups.Select(l=>l.Signature).SequenceEqual(new[]{b.Signature,c.Signature}),
      "refresh reordered remembered standbys");
     refreshed.ResetNetwork();
     await refreshed.Probe(restored.Active);
     await refreshed.Probe(refreshed.Lines[2]);await refreshed.Probe(refreshed.Lines[1]);
     Check(restored.Backups.Select(l=>l.Signature).SequenceEqual(new[]{b.Signature,c.Signature}),"recovery reordered standbys");
    }
     mock.Delay[a.Id]=0;
    for(int i=0;i<3;i++)await sticky.Probe(a);
   await sticky.Decide(route);
   Check(route.Active==b,"failover ignored displayed standby");
   a.Q.Add(1,DateTime.UtcNow);await sticky.Decide(route);
   Check(route.Active==b,"automatic switchback on recovery");
   c.Q.Add(0,DateTime.UtcNow);
   Check(!route.Backups.Contains(a),"failed primary returned during cooldown");
   var until=a.Track.Until;
   for(int i=0;i<4;i++)a.Track.Sample(100,until);
   Check(!a.Track.Recovered(until),"four recovery samples passed");
   a.Track.Sample(100,until);
   Check(a.Track.Recovered(until)&&!a.Track.Recovered(until.AddSeconds(-1)),"cooldown did not require both conditions");
   a.Track.Release();
   Check(route.Backups.First()==a,"failed standby was not replaced");
   c.Q.ResetFailureStreak();
   Check(c.Q.Failures==0&&!c.Q.Ready(DateTime.UtcNow),"reset must not fabricate a healthy sample");
   log("standby retention, promotion order and recovery PASS");
  }
  var dual=p.Copy();
  dual.Backup2=fast.Signature;dual.Backup=preferred.Signature;dual.Last=dual.ManualPrimary=main.Signature;
  dual.Strategy=new(){SameRegion=true,StopOnExhaustion=true};
  var fake=new FixtureApi();
   var resumedAt=DateTime.UtcNow;
   using(var resumed=FixtureEngine(dual.Copy(),log,fake,()=>resumedAt)){
   foreach(var line in resumed.Lines)fake.Delay[line.Id]=100;
   await resumed.Warm();
   var group=resumed.Routes[0];
    Check(group.Pinned==group.Active&&group.PreferredBackup.Signature==dual.Backup&&group.Secondary.Signature==dual.Backup2,"dual restore");
    Check(!group.Allowed(resumed.Lines[3]),"cross-region standby");
    resumedAt=resumedAt.AddSeconds(15);
    resumed.ResumeAuto();
    fake.Delay[group.Active.Id]=0;
    fake.Delay[group.PreferredBackup.Id]=0;
    for(int i=0;i<3;i++)await resumed.Probe(group.Active);
   await resumed.Decide(group);
   Check(group.Active.Signature==dual.Backup2&&group.Secondary.Signature==dual.Last,"second backup not used");
   log("dual standby persistence, verification and promotion PASS");
  }
  var fallbackPref=p.Copy();
  fallbackPref.Strategy=new(){TestUrl="http://fail-target.invalid/",AlternateUrl="http://second.invalid/",Mode="performance"};
   var fallbackApi=new FixtureApi();
   var optimizationClock=DateTime.UtcNow;
    using(var test=FixtureEngine(fallbackPref,log,fallbackApi,()=>optimizationClock)){
   var route=test.Routes[0];var a=test.Lines[0];var b=test.Lines[1];
   fallbackApi.Delay[a.Id]=800;fallbackApi.Delay[b.Id]=40;
   await test.Manual(a,false,pin:true);test.ResumeAuto();
   Check(fallbackApi.Probes[a.Id]==2&&a.Q.Failures==0,"alternate target failed");
   await test.Manual(b,true);
   for(int i=0;i<6;i++){await test.Probe(a);await test.Probe(b);await test.Decide(route);}
   Check(route.Active==a,"protection lost");
   var unlocked=fallbackPref.Copy();unlocked.Strategy=unlocked.Strategy with{ProtectionMinutes=0};
   test.UpdateStrategy(unlocked);
    for(int i=0;i<3;i++){
     optimizationClock=optimizationClock.AddSeconds(5);
     await test.Probe(a);await test.Probe(b);await test.Decide(route);
    }
    Check(route.Active==b,"performance mode ignored sustained improvement");
    log("alternate target and protected performance switch PASS");
  }
  var score=new StabilityRecord();var time=DateTime.UtcNow;
  score.Sample(100,time);score.Sample(110,time);Check(score.Score==null,"insufficient history");
  score.Sample(90,time);score.Service(true,time);score.Observe(new(time,"192.0.2.1","JP","",""));
  score.Observe(new(time,"192.0.2.1","JP","",""));var high=score.Score;
  score.Observe(new(time,"192.0.2.2","JP","",""));
  Check(high>score.Score&&score.Changes.Count==1&&score.Exits.Count==2,"exit scoring");
  var info=Engine.ParseLookup(JsonSerializer.SerializeToElement(new{success=true,ip="192.0.2.3",country_code="JP",connection=new{isp="Test",asn=64500}}),time);
  Check(info.Asn=="AS64500"&&info.Provider=="Test","ASN parse");
  score.Refresh(time.AddDays(8));Check(score.Score==null&&score.Changes.Count==0,"expired score");
  log("history, score weights, cooldown, ASN and expiry PASS");
  p.Favorites.Add(fast.Signature);
  Check(JsonSerializer.Deserialize<Pref>("{}").Favorites.Count==0,"legacy preferences did not initialize favorites");
  string config=JsonSerializer.Serialize(p);

  await e.Probe(fast);await e.Probe(outside);await e.Decide(split);
  api.Blocked=main.Id;
  var manual=e.Manual(main,false,pin:true);
  try{
   Check(r.Changing&&main.Testing&&!manual.IsCompleted,"manual probe did not reserve main route");
   await e.Decide(r);
   await Reject(e.Manual(fast,true),"正在检测");
   Check(r.Active==null&&api.Probes[main.Id]==1,"automatic decision raced manual probe");
   e.ResumeAuto();
  }finally{api.Release.SetResult();}
  await manual;
  api.Blocked=null;
  Check(r.Active==main&&r.Pinned==null,"resume during manual probe restored pin");
  await e.Manual(fast,false,pin:true);
  await e.Manual(main,false);
  Check(r.Active==main&&r.Pinned==null,"switching must release the old pin without locking the new line");

  await e.Manual(main,false,pin:true);
  await e.Manual(preferred,true);
  await Reject(e.Manual(e.Lines[4],true),"同签名");
  await Reject(e.Manual(e.Lines[5],false),"过滤");
  Check(r.Pinned==main&&r.Backups.First()==preferred,"manual selections not applied");
  var now=DateTime.UtcNow;
   preferred.Q.Add(0,now.AddSeconds(-61));
  Check(r.DueBackups(now).FirstOrDefault()==preferred,"failed preferred backup was not scheduled for warming");
  await e.Probe(preferred);

  await e.Decide(r);
  Check(r.Active==main&&r.Pinned==main,"automatic decision changed a pinned primary");
  e.ResumeAuto();
  await e.Decide(r);
  Check(r.Active==main&&r.Pinned==null&&r.PreferredBackup==preferred,"resume did not keep the healthy primary and preferred backup");

   async Task FailMain(){
    e.ResumeAuto();
    api.Delay[main.Id]=0;
   for(int i=1;i<=3;i++){
    await e.Probe(main);await e.Decide(r);
     if(i<3)Check(r.Active==main,"primary changed before three confirmed failures");
   }
    Check(r.Pinned==null,"resume did not release the pin");
   api.Delay[main.Id]=3000;
  }
  await e.Manual(main,false,pin:true);
  int probes=api.Probes[preferred.Id];
  await FailMain();
  Check(r.Active==preferred&&r.PreferredBackup==main&&api.Probes[preferred.Id]==probes+1,"first backup was not retested and promoted");

  await e.Manual(main,false,pin:true);
  await e.Manual(preferred,true);
  api.Delay[preferred.Id]=0;
  probes=api.Probes[preferred.Id];
  await Reject(e.Manual(preferred,false),"探测失败");
  Check(r.Active==main&&r.Pinned==main&&r.PreferredBackup==preferred,"failed manual probe changed selections");
  preferred.Q.Add(900,DateTime.UtcNow);
  await FailMain();
  Check(r.Active==fast&&api.Probes[preferred.Id]==probes+4,"failed backup retest did not fall back to another line");

  await e.Manual(main,false,pin:true);
  await e.Manual(outside,true);
  probes=api.Probes[outside.Id];
  await FailMain();
  Check(r.Active==fast&&r.PreferredBackup==outside&&api.Probes[outside.Id]==probes,"first backup bypassed the regional preference");

  await e.Manual(main,false,pin:true);
  fast.Q.Add(0,DateTime.UtcNow);
  await FailMain();
  Check(r.Active==outside&&api.Probes[outside.Id]==probes+1,"non-strict route did not fall back outside the region");
  Check(split.Active==outside&&api.Selected["GOOGLE"]==outside.Id&&split.Pinned==null&&split.PreferredBackup==null,"main selections changed split route");
  Check(JsonSerializer.Serialize(p)==config&&p.Copy().Favorites.SequenceEqual(p.Favorites),"manual selections changed preferences");

  var strict=p.Copy();strict.Strict=true;
  using var strictEngine=new Engine(strict,log){Api=new HttpClient(new FixtureApi())};
  await Reject(strictEngine.Manual(strictEngine.Lines[3],false),"地区");
  await Reject(strictEngine.Manual(strictEngine.Lines[3],true),"地区");
   log("manual, backup and quality fixture passed");
  }
  static async Task StrategyModesFixture(Action<string> log){
   var at=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);
   var defaults=JsonSerializer.Deserialize<Pref>("{}");
   Check(defaults.Interval==15&&defaults.Strategy is {Mode:"stable",Backup1Seconds:60,Backup2Seconds:60,OrdinarySeconds:900},
    "strategy polling defaults");
   foreach(string mode in new[]{"stable","manual","performance","speed","latency"}){
    var now=at;
    var p=new Pref{Global=true,Strategy=new(){Mode=mode,ProtectionMinutes=1,CooldownMinutes=0,RecoverySuccesses=1},
     Sources={new("fixture","","""
      proxies:
       - {name: first, type: http, server: 127.0.0.1, port: 20401}
       - {name: second, type: http, server: 127.0.0.1, port: 20402}
      """,at)}};
    var api=new FixtureApi();
    var speeds=new Dictionary<Line,double?>();
    using var e=FixtureEngine(p,log,api,()=>now,line=>speeds.GetValueOrDefault(line));
    var route=e.Routes[0];var a=e.Lines[0];var b=e.Lines[1];
    api.Delay[a.Id]=3000;api.Delay[b.Id]=20;
    Check(e.QualityRank(a)==null,"unmeasured rank");
    await e.Manual(a,false,pin:true);e.ResumeAuto();
    Check(e.QualityRank(a) is >0 and <20,"one sample earned excessive points");
    await e.Manual(b,true);
    for(int i=0;i<4;i++){
     now=now.AddSeconds(5);
     await e.Probe(a);await e.Probe(b);await e.Decide(route);
    }
    Check(route.Active==a,mode+" ignored protection");
    Check(e.QualityRank(b)>e.QualityRank(a)&&e.QualityRank(b)<=65,"quality without speed or prior days");
    a.Q.SetManualMedian(1,now);b.Q.SetManualMedian(5000,now);
    a.Track.Observe(new(now,"192.0.2.1","JP","",""));
    a.Track.Observe(new(now,"192.0.2.2","JP","",""));
    a.Bench.DownloadFailed=true;
    await e.Decide(route);
    Check(route.Active==a,mode+" migrated on a diagnostic or exit change");
    now=now.AddSeconds(40);
    if(mode=="speed"){
     api.Delay[a.Id]=20;api.Delay[b.Id]=3000;
     speeds[b]=20;
     for(int i=0;i<3;i++){
      now=now.AddSeconds(5);
      await e.Probe(a);await e.Probe(b);await e.Decide(route);
     }
     Check(route.Active==a,"speed optimized with only one measured line");
     speeds[a]=2;
    }
    bool optimize=mode is "performance" or "speed" or "latency";
    for(int i=0;i<3;i++){
     now=now.AddSeconds(5);
     await e.Probe(a);await e.Probe(b);await e.Decide(route);
     await e.Decide(route);
     Check(route.Active==(optimize&&i==2?b:a),mode+" used the wrong metric or reused comparison evidence");
    }
    var original=route.Active;
    var backup=original==a?b:a;
    api.Delay[original.Id]=0;
    for(int i=0;i<3;i++)await e.Probe(original);
    api.DelayReply=(id,url)=>id==original.Id&&url.Query.Contains("second.invalid")
     ?new(HttpStatusCode.OK){Content=JsonContent.Create(new{delay=900})}:null;
    await e.Decide(route);
    Check(route.Active==original&&(mode=="manual"||original.Q.Failures==0),mode+" ignored recovery during independent review");
    api.DelayReply=null;
    for(int i=0;i<3;i++){
     await e.Probe(original);await e.Decide(route);
     Check(route.Active==(i==2&&mode!="manual"?backup:original),mode+" wrong confirmed failover");
    }
    if(mode=="manual")continue;
    api.Delay[original.Id]=10;
    api.Delay[backup.Id]=3000;
    speeds[original]=20;
    speeds[backup]=2;
    now=now.AddMinutes(1);
    for(int i=0;i<5;i++){
     now=now.AddSeconds(5);
     await e.Probe(original);await e.Probe(backup);await e.Decide(route);
    }
    Check(route.Active==backup&&route.FailedPrimaries.Contains(original.Signature),mode+" automatically returned to the failed primary");
    e.Remember(p);
    Check(p.Copy().FailedPrimaries[route.Key].Contains(original.Signature),"failover history did not round-trip");
   }
   Check(Engine.SpeedGain(null,10)==null&&Engine.SpeedGain(10,null)==null&&
    Engine.SpeedGain(10,12)==null&&Engine.SpeedGain(10,13)==3,"speed requires fresh values on both lines and a meaningful gain");
   log("polling defaults, overall quality, five modes, independent review and no failback PASS");
  }
  static async Task StabilityFixture(Action<string> log){
   var p=new Pref{Global=true,Sources={new("fixture","","""
    proxies:
     - {name: first, type: http, server: 127.0.0.1, port: 20201}
     - {name: second, type: http, server: 127.0.0.1, port: 20202}
     - {name: third, type: http, server: 127.0.0.1, port: 20203}
    """,DateTime.UtcNow)}};
   var clock=DateTime.UtcNow;
   var restoreApi=new FixtureApi();
   using(var template=FixtureEngine(p,log,restoreApi)){
    p.Last=template.Lines[0].Signature;
    p.Selections["MAIN"]=p.Last;
    p.ManualPrimary=template.Lines[1].Signature;
    p.Backup=template.Lines[2].Signature;
   }
   foreach(string mode in new[]{"stable","manual"}){
    var saved=p.Copy();
    saved.Strategy=new(){Mode=mode,StopOnExhaustion=true};
    if(mode=="manual")saved.ManualPrimary="";
    var fixedApi=new FixtureApi();
    using var restored=FixtureEngine(saved,log,fixedApi,()=>clock);
    var route=restored.Routes[0];
    var fixedLine=restored.Lines[mode=="manual"?0:1];
    foreach(var l in restored.Lines)fixedApi.Delay[l.Id]=l==fixedLine?0:20;
    await restored.Warm();
    Check(route.Active==fixedLine&&fixedApi.Selected["MAIN"]==fixedLine.Id&&fixedApi.Switches==1,"saved fixed node was replaced at startup");
    Check(fixedApi.Probes.Count==1,"fixed startup started a background sweep");
    restored.ResetNetwork();
    restored.Tick();
    for(int retry=0;retry<100&&restored.Pending>0;retry++)await Task.Delay(10);
    int requested=fixedApi.Probes.Values.Sum();
    restored.Tick();
    Check(restored.Pending==0&&requested==4&&fixedApi.Probes.Values.Sum()==requested,
     "recovery grace repeated active probes or started background probes");
    clock=clock.AddSeconds(15);
    await restored.Probe(route.PreferredBackup);
    for(int i=0;i<5;i++){await restored.Probe(fixedLine);await restored.Decide(route);}
    Check(fixedLine.Q.ConfirmedFailures>=3&&route.Active==fixedLine&&!route.Paused&&fixedApi.Switches==1,
     "fixed route switched or paused after confirmed failures");
    if(mode=="stable"){
     restored.ResumeAuto();
     await restored.Decide(route);
     Check(route.Active==route.Pool[2]&&fixedApi.Switches==2,"released pin did not permit verified failover");
    }
   }
   var invalid=p.Copy();invalid.ManualPrimary="missing-signature";
   var invalidApi=new FixtureApi();
   using(var missing=FixtureEngine(invalid,log,invalidApi)){
    await Reject(missing.Warm(),"已固定线路缺失");
    Check(invalidApi.Switches==0&&invalidApi.Probes.Count==0,"missing pin silently selected another node");
   }
   var api=new FixtureApi();
   using(var e=FixtureEngine(new Pref{Global=true,Sources=p.Sources},log,api,()=>clock)){
    var route=e.Routes[0];var a=e.Lines[0];var b=e.Lines[1];
    foreach(var l in e.Lines)api.Delay[l.Id]=20;
    await e.Manual(a,false,pin:true);e.ResumeAuto();
    await e.Manual(b,true);
    api.Delay[a.Id]=0;
    e.Alternate="https://FIRST.invalid./another-path";
    for(int i=0;i<4;i++){await e.Probe(a);await e.Decide(route);}
    Check(route.Active==a&&a.Q.ConfirmedFailures==0&&api.Probes[a.Id]==5,"same host counted as two failure targets");
    e.Alternate="http://second.invalid/delay";
    foreach(var controllerStatus in new[]{HttpStatusCode.Unauthorized,HttpStatusCode.NotFound,HttpStatusCode.ServiceUnavailable,HttpStatusCode.OK}){
     api.DelayReply=(id,uri)=>uri.Query.Contains("second.invalid")
      ?new(controllerStatus){Content=JsonContent.Create(new{delay="bad",message="controller unavailable"})}:null;
     int history=a.Q.History.Length;
     await e.Probe(a);await e.Decide(route);
     int probes=api.Probes[a.Id];
     await e.Probe(a);
     Check(a.Q.History.Length==history&&a.Q.ConfirmedFailures==0&&route.Active==a&&api.Probes[a.Id]==probes,
      "controller error counted as a line sample or retried without backoff");
     clock=clock.AddSeconds(15);
    }
    api.DelayReply=(id,uri)=>id==b.Id?new(HttpStatusCode.Unauthorized):
     uri.Query.Contains("second.invalid")?new(HttpStatusCode.GatewayTimeout){Content=JsonContent.Create(new{message="Timeout"})}:null;
    for(int i=0;i<3;i++)await e.Probe(a);
    Check(a.Q.ConfirmedFailures==3,"Mihomo timeout did not count as a confirmed target failure");
    await e.Decide(route);
    Check(route.Active==a&&api.Switches==1&&a.Q.ConfirmedFailures==0,"controller error during backup verification changed route");
    clock=clock.AddSeconds(5);
    api.DelayReply=null;
    for(int i=0;i<3;i++)await e.Probe(a);
    await e.Probe(b);await e.Decide(route);
    Check(route.Active==a&&api.Switches==1,"route switched inside recovery grace");
    clock=clock.AddSeconds(10);
    await e.Decide(route);
    Check(route.Active==b&&api.Switches==2,"confirmed fault did not promote the freshly verified backup");
    api.Delay[a.Id]=20;
    api.LoseReadback=true;
    await Reject(e.Manual(a,false,pin:true),"内核未能完成线路切换");
    Check(route.Active==b&&api.Selected["MAIN"]==a.Id,"failed readback committed an unconfirmed selector");
    clock=clock.AddSeconds(5);
    await e.Decide(route);
    Check(route.Active==b&&api.Selected["MAIN"]==b.Id,"recovery did not restore the last confirmed selector");
   }
   var budget=new Engine.ProbeBudget(1);
   for(int i=0;i<8;i++)budget.Observe(true,3);
   Check(budget.Limit(3)==3,"healthy background samples did not restore capacity");
   for(int i=0;i<4;i++)budget.Observe(false,3);
   Check(budget.Limit(3)==1,"background failures did not throttle capacity");
   log("fixed startup, recovery grace, controller isolation, verified failover and adaptive budget PASS");
  }
 sealed class DiagnosticApi:HttpMessageHandler{
  protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
   var host=request.RequestUri.Host;
   Check(request.RequestUri.Scheme=="https"&&request.RequestUri.AbsolutePath=="/cdn-cgi/trace"&&!request.Headers.Contains("Cookie")&&request.Headers.Authorization==null,"diagnostic scope");
   return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("h="+host+"\nip=198.51.100.2\nloc=JP\n")});
  }
 }
 sealed class BatchStub:HttpMessageHandler{
  public int Running,Peak;
  public readonly TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
  public readonly System.Collections.Concurrent.ConcurrentBag<string> Requests=new();
  protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
   int current=Interlocked.Increment(ref Running);
   lock(Requests)Peak=Math.Max(Peak,current);
   Requests.Add(request.RequestUri.Host);
   try{
    await Release.Task.WaitAsync(token);
    return new HttpResponseMessage(HttpStatusCode.OK);
   }finally{Interlocked.Decrement(ref Running);}
  }
 }
 static async Task CheckSiteBatch(){
  var p=JsonSerializer.Deserialize<Pref>("{}");
  Check(p.SiteHosts.Count==10&&p.SiteSeconds==30,"website defaults");
  p.SiteHosts.Remove("www.youtube.com");
  p.Rules.Add(new UserRule("DOMAIN-SUFFIX","google.com","REJECT"));
  p=p.Copy();
  using var stub=new BatchStub();
  using var client=new HttpClient(stub);
  var reports=new System.Collections.Concurrent.ConcurrentBag<SiteResult>();
  var batch=SiteProbe.Batch(client,p,reports.Add,default);
  Check(stub.Peak==5&&!batch.IsCompleted&&reports.Count==2,"bounded website probes and immediate rule results");
  stub.Release.SetResult();
  await batch.WaitAsync(TimeSpan.FromSeconds(3));
  Check(stub.Requests.Count==7&&!stub.Requests.Contains("www.youtube.com")&&stub.Peak==5&&reports.Count==9&&reports.Count(x=>x.State=="规则拦截")==2,"selected sites and rule enforcement");
  Check(reports.Where(x=>x.Code==200).All(x=>x.Ms>0),"missing website measurements");
  reports.Clear();
  await SiteProbe.Batch(client,p,reports.Add,default,"claude.ai");
  await SiteProbe.Batch(client,p,reports.Add,default,"www.youtube.com");
  await SiteProbe.Batch(client,p,reports.Add,default,"unknown.invalid");
  Check(reports.Single().Host=="claude.ai"&&stub.Requests.Count==8,"isolated single site");
  p.Global=true;p.SiteHosts=["www.google.com"];reports.Clear();
  await SiteProbe.Batch(client,p,reports.Add,default);
  Check(reports.Single().Code==200,"global mode is independent of custom blocking");
  using var blocked=new BatchStub();
  using var second=new HttpClient(blocked);
  using var stop=new CancellationTokenSource();
  reports.Clear();
  var cancelled=SiteProbe.Batch(second,p,reports.Add,stop.Token);
  stop.Cancel();await cancelled.WaitAsync(TimeSpan.FromSeconds(2));
  Check(reports.IsEmpty,"cancelled site batch leaked results");
 }
  static void MainExitFixture(){
   var at=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);
   MainExitSample Sample(string ip,int seconds=0)=>new(at.AddSeconds(seconds),Shell.MainExitAddress(ip));
   var v4=Sample("192.0.2.1");
   var v6=Sample("2001:db8::1");
   var missing=Sample("",30);
   MainExitKind Classify(MainExitSample prior,MainExitSample sample,bool routeChanged=false,bool reset=false,int period=30)
    =>Shell.ClassifyMainExit(prior,sample,routeChanged,reset,period);
   Check(Classify(null,v4)==MainExitKind.Baseline,"first main exit sample");
   Check(Classify(v4,Sample("192.0.2.1",30))==MainExitKind.Same,"same IPv4 observation");
   Check(Classify(v6,Sample("2001:0DB8:0:0:0:0:0:0001",30))==MainExitKind.Same,"equivalent IPv6 spelling");
   Check(Classify(v4,Sample("::ffff:192.0.2.1",30))==MainExitKind.Same,"IPv4-mapped equivalent");
   Check(Classify(v4,Sample("192.0.2.2",30))==MainExitKind.AddressChanged,"same-node IPv4 change");
   Check(Classify(v6,Sample("2001:db8::2",30))==MainExitKind.AddressChanged,"same-node IPv6 change");
   Check(Classify(v4,Sample("2001:db8::1",30))==MainExitKind.FamilyChanged&&
    Classify(v6,Sample("192.0.2.1",30))==MainExitKind.FamilyChanged,"address family switch");
   Check(Classify(v4,Sample("192.0.2.1",30),routeChanged:true)==MainExitKind.RouteBaseline&&
    Classify(null,v6,routeChanged:true,reset:true)==MainExitKind.RouteBaseline,"route change or core rebuild creates a baseline");
   Check(Classify(v4,missing,routeChanged:true)==MainExitKind.Failed&&
    Classify(v4,Sample("invalid",30))==MainExitKind.Failed,"missing or invalid exit address");
   Check(Classify(missing,Sample("192.0.2.2",31))==MainExitKind.Gap&&
    Classify(null,v4,reset:true)==MainExitKind.Gap,"failure or reset breaks continuity");
   Check(Classify(v4,Sample("192.0.2.2",50))==MainExitKind.AddressChanged&&
    Classify(v4,Sample("192.0.2.2",51))==MainExitKind.Gap&&
    Classify(v4,Sample("192.0.2.2",-1))==MainExitKind.Gap,"automatic interval and clock discontinuity");
   Check(Classify(v4,Sample("192.0.2.2",90),period:0)==MainExitKind.AddressChanged&&
    Classify(v4,Sample("192.0.2.2",91),period:0)==MainExitKind.Gap,"manual comparison window");
  }
  static async Task HealthFixture(){
  using var client=new HttpClient(new DiagnosticApi());
  var exit=await Health.Read(client,"www.cloudflare.com",default);
    Check(exit.Ip=="198.51.100.2"&&exit.Region=="JP","main exit trace");
    Check(Health.Parse("www.cloudflare.com",200,45,"h=claude.ai\nip=198.51.100.2").Ip=="","wrong main exit source");
    var old=JsonSerializer.Deserialize<Pref>("{\"Ui\":{\"Layout\":\"sites mode health route\",\"Theme\":\"dark\"}}");
    Check(old.Ui.ExitPeriod==0&&old.Ui.Layout=="sites mode health route"&&old.Ui.Theme=="dark","3.0 layout compatibility");
    old.Ui.ExitPeriod=30;old.Ui.Validate();Check(old.Copy().Ui.ExitPeriod==30,"main exit period persistence");
    var web=await Health.Read(client,"claude.ai",default);
  var api=await Health.Read(client,"api.anthropic.com",default);
  Check(web.Ip=="198.51.100.2"&&web.Region=="JP","trace parse");
  Check(Health.Parse("claude.ai",403,400,"h=claude.ai\nip=198.51.100.4").Ip=="","blocked response");
  Check(Health.Parse("claude.ai",200,300,"h=www.cloudflare.com\nip=198.51.100.4").Ip=="","foreign origin");
  Check(Health.Parse("api.anthropic.com",200,300,"h=api.anthropic.com\nip=2001:db8::1").Ip=="2001:db8::1","IPv6");
  Check(Health.Parse("status.claude.com",200,1,"{\"status\":{\"indicator\":\"major\"}}").State=="重大故障","status parse");
  var now=new DateTime(2026,1,1,1,0,0);var book=new ExitBook();
  Check(book.Observe(web,"A",now)=="首次观察","first");
  book.Observe(api,"A",now);
  Check(book.Observe(web,"A",now)==""&&book.Observe(web with{Ip=""},"A",now)=="","duplicate or timeout");
  Check(book.Observe(web with{Ip="198.51.100.4"},"A",now)=="出口变化"&&book.Changes.Count==1,"drift");
  Check(book.Events[0].PreviousIp==web.Ip&&book.Events[0].PreviousRoute=="A","exit history old address");
  Check(book.Observe(api,"B",now)=="线路变化","route label");
  var mixed=new ExitBook();
  mixed.Observe(web,"A",now,"first");
  Check(mixed.Observe(web with{Ip="2001:db8::1"},"A",now,"first")=="地址族变化"&&
   mixed.Observe(web,"A",now,"second")=="线路变化"&&mixed.Changes.Count==0,"family and route are not IP churn");
  book.Observe(web,"A",now.AddDays(1));
  Check(book.Changes["claude.ai"]==1,"day rollover");
  for(int i=1;i<=80;i++)book.Observe(web with{Ip="198.51.100."+i},"A",now.AddDays(1));
  Check(book.Events.Count(x=>x.Host=="claude.ai")==60&&book.Events.Any(x=>x.Host=="api.anthropic.com"),"history limit");
  Check(JsonSerializer.Deserialize<ExitBook>(JsonSerializer.Serialize(book)).Events.Count==62,"history persistence");
  var settings=JsonSerializer.Deserialize<Pref>("{}");
  Check(settings.Parallel==12&&settings.TimeoutSeconds==3&&settings.NotifyExit&&settings.WarnUsage&&!settings.Compact,"legacy tuning defaults");
  settings.Parallel=4;settings.TimeoutSeconds=5;settings.Compact=true;
  Check(settings.Copy() is {Parallel:4,TimeoutSeconds:5,Compact:true},"saved tuning");
  Check(!settings.ReferenceCheck&&settings.MonitorSeconds==0,"legacy consent");
 }
 internal static async Task Reply(TcpListener t,CancellationToken stop){
  try{while(!stop.IsCancellationRequested){
   using var conn=await t.AcceptTcpClientAsync(stop);
   // A cancelled probe may close this socket. Keep serving the next request.
   try{
   var stream=conn.GetStream();var buf=new byte[8192];int n=await stream.ReadAsync(buf,stop);
   if(n==0)continue;
   var request=Encoding.ASCII.GetString(buf,0,n);
   if(request.StartsWith("CONNECT ")){
    await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"),stop);
    n=await stream.ReadAsync(buf,stop);request=Encoding.ASCII.GetString(buf,0,n);
   }
   if(request.Contains("/fixture.bin")){
    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {Engine.SpeedBytes}\r\nConnection: close\r\n\r\n"),stop);
    var block=new byte[65536];
    for(int i=0;i<Engine.SpeedBytes;i+=block.Length)await stream.WriteAsync(block,stop);
    continue;
   }
   if(request.Contains("/timing")){
    await Task.Delay(180,stop);
    await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\nConnection: keep-alive\r\n\r\n"),stop);
    using var bound=CancellationTokenSource.CreateLinkedTokenSource(stop);
    bound.CancelAfter(1500);
    try{
     if(await stream.ReadAsync(buf,bound.Token)>0){
      await Task.Delay(25,stop);
      await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"),stop);
     }
    }catch(Exception e)when(e is OperationCanceledException or IOException){}
    continue;
   }
   if(request.Contains("/check-ip")){
    var ip="198.51.100."+(((IPEndPoint)t.LocalEndpoint).Port%250+1);
    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {ip.Length}\r\nConnection: close\r\n\r\n"+ip),stop);continue;
   }
   await Task.Delay(35,stop);await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"),stop);
   }catch(IOException)when(!stop.IsCancellationRequested){}
  }}catch(Exception e)when(e is OperationCanceledException or SocketException){}
 }
  static async Task LocalPortFixture(Pref fixture,Action<string> log){
   int port=Engine.FreePort();
   using var occupied=new TcpListener(IPAddress.Loopback,port){ExclusiveAddressUse=true};
   occupied.Start();

   var config=fixture.Copy();
   config.Strategy=new(){Port=port};
   using(var conflict=new Engine(config.Copy(),log))
    await Reject(conflict.Start(),"TCP 或 UDP");
   occupied.Stop();
   using(var udpBlock=new UdpClient(AddressFamily.InterNetwork){ExclusiveAddressUse=true}){
    udpBlock.Client.Bind(new IPEndPoint(IPAddress.Loopback,port));
    using var conflict=new Engine(config.Copy(),log);
    await Reject(conflict.Start(),"TCP 或 UDP");
   }

   const string testUrl="http://192.0.2.1/check-ip";
   const string probeUrl="http://192.0.2.2/generate_204";
   using var old=new Engine(config.Copy(),log){TestUrl=probeUrl,Alternate=probeUrl};
   await old.Start();await old.Warm();
   await old.Select(old.Routes[0],old.Lines[0]);
   using var proxy=new HttpClient(new HttpClientHandler{Proxy=new WebProxy($"http://127.0.0.1:{port}")})
    {Timeout=TimeSpan.FromSeconds(4)};
   string original=await proxy.GetStringAsync(testUrl);
   Engine.CheckLocalPort(port,old);

   using var time=new CancellationTokenSource(TimeSpan.FromSeconds(5));
   using var held=new TcpClient();
   await held.ConnectAsync(IPAddress.Loopback,port,time.Token);
   time.CancelAfter(Timeout.InfiniteTimeSpan);
   using(var abandoned=new Engine(config.Copy(),log)){
    await abandoned.Start(old);
    Check(abandoned.Port==port&&!old.Dead,"staging moved the fixed port or stopped the old core");
   }
   var greeting=new byte[]{5,1,0};
   var stream=held.GetStream();
   time.CancelAfter(TimeSpan.FromSeconds(5));
   await stream.WriteAsync(greeting,time.Token);
   var socksReply=new byte[2];
   for(int offset=0;offset<socksReply.Length;){
    int count=await stream.ReadAsync(socksReply.AsMemory(offset),time.Token);
    Check(count>0,"cancelled candidate closed an existing TCP connection");
    offset+=count;
   }
   Check(socksReply.SequenceEqual(new byte[]{5,0}),"cancelled candidate broke SOCKS5");
   Check(original==await proxy.GetStringAsync(testUrl),"cancelled candidate changed HTTP forwarding");

   using(var rollback=new Engine(config.Copy(),log)){
    await rollback.Start(old);
    await Reject(rollback.CommitPortHandoff(old,()=>throw new IOException("test rollback")),"已恢复原监听");
    using var fresh=new HttpClient(new HttpClientHandler{Proxy=new WebProxy($"http://127.0.0.1:{port}")}){Timeout=TimeSpan.FromSeconds(4)};
    Check(original==await fresh.GetStringAsync(testUrl),"new connection after rollback");
    log("fixed port rollback after failed commit PASS");
   }
   var changed=config.Copy();
   changed.Rules.Add(new("IP-CIDR","192.0.2.1/32","REJECT"));
   using var next=new Engine(changed,log){TestUrl=probeUrl,Alternate=probeUrl};
   await next.Start(old);await next.Warm();
   await next.Select(next.Routes[0],next.Lines[1]);
   next.VerifyPortHandoff(old);
   Check(next.Port==port&&original==await proxy.GetStringAsync(testUrl),"staged candidate received public traffic");
   await next.CommitPortHandoff(old);
   old.Dispose();
   using var after=new HttpClient(new HttpClientHandler{Proxy=new WebProxy($"http://127.0.0.1:{port}")})
    {Timeout=TimeSpan.FromSeconds(4)};
   try{
    using var response=await after.GetAsync(testUrl);
    Check(!response.IsSuccessStatusCode,"same fixed port did not switch workers");
   }catch(HttpRequestException){}

   using var echo=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
   using var udpClient=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
   int echoPort=((IPEndPoint)echo.Client.LocalEndPoint).Port;
   byte[] datagram={0,0,0,1,127,0,0,1,(byte)(echoPort>>8),(byte)echoPort,42};
   using var udpTime=new CancellationTokenSource(TimeSpan.FromSeconds(5));
   await udpClient.SendAsync(datagram.AsMemory(),new IPEndPoint(IPAddress.Loopback,port),udpTime.Token);
   var received=await echo.ReceiveAsync(udpTime.Token);
   Check(received.Buffer.SequenceEqual(new byte[]{42}),"SOCKS5 UDP payload not forwarded");
   await echo.SendAsync(received.Buffer.AsMemory(),received.RemoteEndPoint,udpTime.Token);
   var returned=await udpClient.ReceiveAsync(udpTime.Token);
   Check(returned.RemoteEndPoint.Port==port&&returned.Buffer.SequenceEqual(datagram),"SOCKS5 UDP reply did not use the fixed port");
   log("fixed loopback port conflicts, cancelled handoff, HTTP/SOCKS5 and UDP forwarding PASS");
  }
   public static async Task Run(string mode){
   bool stabilityOnly=Environment.GetEnvironmentVariable("LEEMON_STABILITY_FIXTURE")=="1";
   Store.Root=Path.Combine(AppContext.BaseDirectory,"checks");
   Directory.CreateDirectory(Store.Root);
    using var file=new StreamWriter(Store.FileOf(stabilityOnly?"stability-result.txt":"result.txt")){AutoFlush=true};
    try{
     var sha=new string('a',64);
     Check(AppUpdate.Validate("HiProx","4.5.1","HiProx-4.5.1-full.nupkg",sha)==new Version(4,5,1),"valid release");
     int attempts=0;
     var fallback=await AppUpdate.WithFallback(api=>{
      attempts++;
      return api?Task.FromResult(true):Task.FromException<bool>(new HttpRequestException());
     },CancellationToken.None);
     Check(fallback&&attempts==2,"update fallback");
     attempts=0;
     try{
      await AppUpdate.WithFallback(api=>{
       attempts++;
       return Task.FromResult(AppUpdate.Validate("HiProx","4.5.1","HiProx-4.5.0-full.nupkg",sha));
      },CancellationToken.None);
      throw new Exception("mismatched release accepted");
     }catch(InvalidDataException){Check(attempts==1,"invalid release retried");}
     Check(AppUpdate.Failure(new HttpRequestException("403",null,System.Net.HttpStatusCode.Forbidden)).Contains("拒绝"),"403 status");
     Check(AppUpdate.Failure(new HttpRequestException("429",null,System.Net.HttpStatusCode.TooManyRequests)).Contains("已限流"),"429 status");
     file.WriteLine("update manifest, fallback and HTTP errors PASS");
     MainExitFixture();file.WriteLine("offline main exit classification PASS");
     if(stabilityOnly){
     QualityFixture();PolicyFixture();
      await ManualFixture(file.WriteLine);await StabilityFixture(file.WriteLine);await StrategyModesFixture(file.WriteLine);
     file.WriteLine("PASS");
     return;
    }
   var oldDir=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"HiProx-test-"+Guid.NewGuid().ToString("N"))).FullName;
   try{
    var legacy=new Pref{Region="JP",Favorites={"demo"},Rules={new("DOMAIN","example.com","MAIN")}};
    legacy.Sources.Add(new Source("sample","https://example.invalid/test","proxies: []",DateTime.UtcNow){Remark="测试订阅"});
    var oldBytes=ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(legacy),null,DataProtectionScope.CurrentUser);
    var oldFile=Path.Combine(oldDir,"settings.bin");
    File.WriteAllBytes(oldFile,oldBytes);
    var migrated=AppUpdate.ReadLegacy(oldDir);
    Check(migrated.Sources.Single().Remark=="测试订阅","legacy source remark");
    Check(migrated.Region=="JP"&&migrated.Favorites.Single()=="demo"&&migrated.Rules.Count==1&&File.ReadAllBytes(oldFile).SequenceEqual(oldBytes),"legacy migration");
    File.Delete(oldFile);
    file.WriteLine("4.0 migration and unchanged original PASS");
   }finally{if(!Directory.EnumerateFileSystemEntries(oldDir).Any())Directory.Delete(oldDir);}
   Check(AuthorSupport.Profile("sample_123-a")=="https://afdian.com/a/sample_123-a","author profile");
   foreach(var invalid in new[]{"","../other","other?x=1","//example.org","a#b","a\n","a@b"})
    Check(AuthorSupport.Profile(invalid)=="","reject invalid profile");
   file.WriteLine("support profile and URL boundaries PASS "+AuthorSupport.Url);
   ImportCases.Run();
   await SpeedChecks.Run();file.WriteLine("speed QA PASS");
   var h=new DnsHistory();
   var primaryDns=h.Add(new DnsReading("国内","223.5.5.5",35,140,""));
   var altDns=new DnsHistory().Add(new DnsReading("国内","119.29.29.29",33,138,""));
   Check(DnsHistory.Choose(new[]{primaryDns,altDns},primaryDns.Server,0)==primaryDns.Server,"DNS hysteresis");
   for(int j=1;j<=3;j++){
    var lost=h.Add(primaryDns with{Error="timeout"});
    Check(DnsHistory.Choose(new[]{lost,altDns},primaryDns.Server,h.Failures)==(j<3?primaryDns.Server:altDns.Server),"DNS failure threshold");
   }
   Check(!DnsProbe.Public(IPAddress.Parse("198.18.0.1"))&&!DnsProbe.Public(IPAddress.Loopback),"reject fake answers");
   Check(DnsHistory.Choose(new[]{primaryDns with{Error="timeout"}},primaryDns.Server,3)==null,"DNS all failed");
   Check(Shell.NetworkHash("wifi|same gateway|network A")!=Shell.NetworkHash("wifi|same gateway|network B"),"network fingerprint");
   var resolverFixture=new ResolverPlan{Enabled=true,Picks=new[]{"223.5.5.5","tls://9.9.9.9","119.29.29.29"}};
   var resolverConfig=new Map();resolverFixture.Configure(resolverConfig,false,false);
   var resolverPolicy=(Map)resolverConfig["dns"];
   Check(((string[])resolverPolicy["proxy-server-nameserver"]).Single()==resolverFixture.Picks[2],"node resolver binding");
   var savedPicks=resolverFixture.Picks;
   Check(!await resolverFixture.RecoverNode("fixture",CancellationToken.None,
    s=>Task.FromResult(new DnsReading("节点",s,0,0,"timeout")))&&resolverFixture.Picks==savedPicks,"keep DNS on total failure");
   Check(await resolverFixture.RecoverNode("fixture",CancellationToken.None,
    s=>Task.FromResult(new DnsReading("节点",s,5,10,s=="223.5.5.5"?"":"timeout"))),"DNS backup not selected");
   Check(resolverFixture.Picks[2]=="223.5.5.5"&&savedPicks[2]=="119.29.29.29"&&
    resolverFixture.Networks["fixture"].SequenceEqual(resolverFixture.Picks),"DNS recovery mutated old profile");
   resolverFixture.Configure(resolverConfig,true,false);
   Check((string)((Map)resolverConfig["dns"])["enhanced-mode"]=="fake-ip","TUN DNS mode");
   resolverFixture.Configure(resolverConfig,false,false);
   Check((string)((Map)resolverConfig["dns"])["enhanced-mode"]=="redir-host","ordinary DNS mode");
   file.WriteLine("DNS recovery, TUN modes, ranking, profile identity and resolver bindings PASS");
   var sampleQuality=new Quality();var now=DateTime.UtcNow;
   foreach(var ms in new[]{72,83,700})sampleQuality.Add(ms,now);
   Check(sampleQuality.DisplayMs==83&&sampleQuality.LastMs==700,"median");
   sampleQuality.Add(0,now);sampleQuality.Add(60,now);
   Check(sampleQuality.DisplayMs==60,"failed probe breaks median");
   Check(!Engine.SampleReady(32768,5999)&&Engine.SampleReady(32768,6000)&&
    !Engine.SampleReady(8192,11999)&&Engine.SampleReady(8192,12000)&&!Engine.SampleReady(100,18000),"adaptive download");
   var partialRead=new BenchReading();
   var stall=Reject(Engine.ReadDownload(new SlowBody(8000),CancellationToken.None),"停顿");
   var partialSpeed=await Engine.ReadDownload(new SlowBody(1010),CancellationToken.None,partialRead);
   await stall;
   Check(partialSpeed>0&&partialRead.Bytes>=32768&&partialRead.Bytes<Engine.SpeedBytes&&partialRead.BodyMs>=6000,"slow download");
   file.WriteLine("adaptive download and stalled transfer PASS");
   var hy=new Pref{Sources={new("fixture","","proxies: [{name: QUIC, type: hysteria2, server: hy.example, port: 443, password: demo}, {name: other, type: hysteria2, server: hy.example, port: 444, password: demo, handshake-timeout: 7}]",DateTime.UtcNow)}};
   using(var quic=new Engine(hy,file.WriteLine)){
    Check(quic.Lines.Select(l=>Convert.ToInt32(l.Def["handshake-timeout"])).SequenceEqual(new[]{10,7}),"QUIC shared handshake");
   }
   await Reject(Engine.ReadDownload(new MemoryStream(new byte[100]),CancellationToken.None),"提前结束");
   const string example="https://example.invalid/sub/%2Fabc?token=dummy%2Bkey%3D&name=one+two#test";
   var share=new Pref{Sources={new Source("Test",example,"",DateTime.UtcNow),new Source("Local","","",DateTime.UtcNow)}};
   Check(SubscriptionShare.Address(share.Copy(),0)==example,"URL preservation");
   foreach(int idx in new[]{-1,1,99}){
    try{SubscriptionShare.Address(share,idx);throw new Exception("invalid share");}
    catch(InvalidDataException){}
   }
   byte[] png=SubscriptionShare.Qr(example);
   Check(png.Length>100&&png[0]==137&&png[1]==80,"local QR");
   if(Environment.GetEnvironmentVariable("LEEMON_QR_FIXTURE")=="1")File.WriteAllBytes(Store.FileOf("dummy.png"),png);
   file.WriteLine("subscription URL and QR PASS");
   SubscriptionUsage.SelfTest();await HealthFixture();file.WriteLine("diagnostics and usage PASS");
   RuleChecks.Run();Shell.PreviewChecks();file.WriteLine("3.0 vault, routes and monitoring PASS");
   var sample=new List<UserRule>{new("DOMAIN-SUFFIX","example.com","MAIN"),new("DOMAIN","api.example.com","REJECT"),new("IP-CIDR","10.0.0.0/8","MAIN")};
   Check(UserRule.Warnings(sample).Length==2&&UserRule.Preview(sample,"api.example.com").Contains("第 1 条")&&UserRule.Preview(sample,"10.0.0.1").Contains("直连"),"preview precedence");
   Check(JsonSerializer.Deserialize<Pref>("{}").Rules.Count==0,"old settings upgrade");
   Check(new UserRule("DOMAIN","例子.测试","DIRECT").Normalize().Value=="xn--fsqu00a.xn--0zwm56d","IDN");
   file.WriteLine("rule validation, ordering, preview PASS");
   await SiteChecks.Run();await CheckSiteBatch();file.WriteLine("website status, selection, concurrency and cancellation PASS");
   QualityFixture();
   PolicyFixture();
     await ManualFixture(file.WriteLine);
     await StabilityFixture(file.WriteLine);
     await StrategyModesFixture(file.WriteLine);
   using var primary=new TcpListener(IPAddress.Loopback,0);primary.Start();
   using var backup=new TcpListener(IPAddress.Loopback,0);backup.Start();
   using var cancel=new CancellationTokenSource();
   _=Reply(primary,cancel.Token);_=Reply(backup,cancel.Token);
    var p=new Pref{Sources={new("fixture","","proxies:\n - {name: first, type: http, server: 127.0.0.1, port: "+((IPEndPoint)primary.LocalEndpoint).Port+"}\n - {name: second, type: http, server: 127.0.0.1, port: "+((IPEndPoint)backup.LocalEndpoint).Port+"}",DateTime.UtcNow)}};
    await LocalPortFixture(p,file.WriteLine);
    var port51=((IPEndPoint)primary.LocalEndpoint).Port;
    var nodes51=Enumerable.Range(1,99).Select(i=>" - {name: Test"+i+", type: http, server: 127.0.0.1, port: "+port51+", username: qa"+i+", password: fixture}");
    var sample51=new Pref{Global=true,Sources={new("queue","","proxies:\n"+string.Join("\n",nodes51),DateTime.UtcNow)}};
    using(var batch=new Engine(sample51,file.WriteLine){NetworkAvailable=()=>true,TestUrl="http://192.0.2.1/generate_204",Alternate="http://192.0.2.2/generate_204"}){
     var distinct=batch.Lines.DistinctBy(line=>line.Signature).Take(3).ToArray();
    Check(distinct.Length==3,"independent test routes missing");
    {
     for(int j=0;j<4;j++)batch.ObserveProbe(distinct[0],0);
     Check(!batch.CommonProbeFailure,"one failing route caused common failure");
     foreach(var line in distinct)batch.ObserveProbe(line,0);
     Check(batch.CommonProbeFailure,"common failure missed");
     batch.ObserveProbe(distinct[0],12);
     Check(!batch.CommonProbeFailure,"successful probe must clear common failure");
     file.WriteLine("common failure detection PASS");
    }
    await batch.Start();
     var ids=batch.Lines.Where(l=>!l.Excluded).Select(l=>l.Id).ToArray();
     Check(ids.Length==99,"99 local routes");
     var active=batch.Routes[0].Active;
     await batch.RunSpeedQueue(ids,()=>{},quick:true);
     var state=JsonSerializer.SerializeToElement(batch.SpeedState());
     file.WriteLine("99 local routes done "+state.GetProperty("done")+" failed "+state.GetProperty("failed"));
     Check(!batch.SpeedBusy&&state.GetProperty("done").GetInt32()==99&&state.GetProperty("failed").GetInt32()==0&&batch.Routes[0].Active==active,"99 quick queue");
     file.WriteLine("99 local routes queue PASS");
     // The fixture serves HTTP 200 instead of 204 and has no configured DNS worker.
     // This forces a shared failure without sending probes to public resolvers.
     batch.TestUrl="http://192.0.2.1/check-ip";
     batch.Pref.SmartDns=new(){Enabled=true,Picks=new[]{"223.5.5.5","tls://9.9.9.9","119.29.29.29"}};
     await Reject(batch.RunSpeedQueue(ids,()=>{},quick:true),"节点 DNS 实时复核异常");
     var stopped=JsonSerializer.SerializeToElement(batch.SpeedState());
     Check(!batch.SpeedBusy&&stopped.GetProperty("interrupted").GetBoolean()&&
      stopped.GetProperty("delayDone").GetInt32()<ids.Length&&stopped.GetProperty("failed").GetInt32()==0,
      "shared outage must not mark every route dead");
     file.WriteLine("common outage early stop PASS");
    }
   p.AI="日本";p.Exclude.Add("出口重复");
   p.Rules=new(){
    new("DOMAIN","exact.example.com","MAIN"),new("DOMAIN-SUFFIX","example.com","REJECT"),
    new("IP-CIDR","192.0.2.40/32","REJECT"),new("IP-CIDR6","2001:db8::/32","REJECT"),
    new("DOMAIN","claude.ai","MAIN"),new("DOMAIN","api.anthropic.com","REJECT",false)
   };
   Check(p.Copy().Rules.SequenceEqual(p.Rules)&&UserRule.Policy(p,"claude.ai")=="MAIN"&&UserRule.Policy(p,"api.anthropic.com")=="AI","saved custom routing");
   var straight=p.Copy();straight.DirectMode=true;Check(Engine.BuildRules(straight).Last()=="MATCH,DIRECT"&&!Engine.BuildRules(straight).Any(x=>x.EndsWith(",MAIN")),"direct route");file.WriteLine("direct route PASS");
   var global=p.Copy();global.Global=true;
   global.Strategy=new(){KeepAliveSeconds=30,Dns="1.1.1.1",StopOnExhaustion=true};global.Google="美国";
   global.SmartDns=new(){Enabled=true,Picks=new[]{"223.5.5.5","tls://9.9.9.9","119.29.29.29"}};
   using(var all=new Engine(global,file.WriteLine){NetworkAvailable=()=>true,TestUrl="http://192.0.2.1/generate_204",Alternate="http://192.0.2.1/generate_204"}){
    Check(all.Routes.Count==1&&Engine.BuildRules(global).Last()=="MATCH,MAIN","global selection");
    var tunFixture=new Map();
    global.SmartDns.Configure(tunFixture,true,true);
    var tunDns=(Map)tunFixture["dns"];
    all.ConfigureTunResolvers(tunDns);
    Check(((string[])tunDns["proxy-server-nameserver"]).Single()=="https://doh.pub/dns-query"&&
     ((string[])tunDns["direct-nameserver"]).Single()=="https://223.5.5.5/dns-query"&&
     global.SmartDns.Picks[2]=="119.29.29.29","TUN should isolate encrypted DNS from saved picks");
    Check(!await all.DesktopPathReady(CancellationToken.None),"ordinary mode cannot pass TUN path validation");
    await all.Start();await all.Warm();
    Check(await all.VerifyTunPath(all.Routes[0].Active),"post-switch route probe");
    Check(all.SiteReady&&await all.BindSite(Engine.SiteCompareGroup,all.Lines.First(),CancellationToken.None)!=null,"site group unavailable");
    file.WriteLine("smart DNS core + web group PASS");
    if(Environment.GetEnvironmentVariable("HIPROX_DNS_PUBLIC_QA")=="1"){
     using var limit=new CancellationTokenSource(30000);
     var readings=await Task.WhenAll(Enumerable.Range(0,3).SelectMany(i=>DnsProbe.Servers(DnsProbe.Defaults[i]).Select(s=>DnsProbe.Measure(i,s,limit.Token))));
     foreach(var row in readings)file.WriteLine($"public {row.Group} {row.Server} dns={row.Ms} tls={row.Connect} {row.Error}");
     foreach(var dnsGroup in DnsProbe.Groups)file.WriteLine(dnsGroup+" validated "+readings.Count(r=>r.Group==dnsGroup&&r.Error==""));
     var selection=DnsProbe.Groups.Select(g=>readings.FirstOrDefault(r=>r.Group==g&&r.Error=="")?.Server).ToArray();
     if(selection.All(s=>s!=null)){
      var plan=global.Copy();plan.SmartDns.Picks=selection;
      using var testDns=new Engine(plan,file.WriteLine);
      await testDns.Start();
      for(int g=0;g<ResolverPlan.Scopes.Length;g++){
       try{await Shell.VerifyResolver(testDns,g);file.WriteLine("core DNS verified "+DnsProbe.Hosts[g]);}
       catch(ResolverCheckFailed){
        using var reply=await testDns.Api.GetAsync("dns/query?name="+DnsProbe.Hosts[g]+"&type=A&hiprox-resolver="+ResolverPlan.Scopes[g]);
        file.WriteLine("DNS first failed "+reply.StatusCode+" "+(await reply.Content.ReadAsStringAsync()).Split('}')[0].Substring(0,Math.Min(90,(await reply.Content.ReadAsStringAsync()).Split('}')[0].Length)));
        plan.SmartDns.Picks[g]=readings.Last(r=>r.Group==DnsProbe.Groups[g]&&r.Error=="").Server;
        using var retryDns=new Engine(plan,file.WriteLine);await retryDns.Start();
        await Shell.VerifyResolver(retryDns,g);file.WriteLine("core DNS alternate verified "+DnsProbe.Hosts[g]);
       }
      }
     }
    }
    var rules=(await all.Api.GetFromJsonAsync<JsonElement>("rules")).GetProperty("rules").EnumerateArray().ToArray();
    Check(!rules.Any(x=>x.GetProperty("proxy").GetString()=="REJECT"),"global did not suspend custom rules");
    Check(rules.Last().GetProperty("proxy").GetString()=="MAIN"&&!rules.Any(x=>x.GetProperty("proxy").GetString() is "GOOGLE" or "AI"||x.GetProperty("type").GetString()=="GeoIP"),"global rules");
    using var via=new HttpClient(new HttpClientHandler{Proxy=new WebProxy("http://127.0.0.1:"+all.Port)}){Timeout=TimeSpan.FromSeconds(4)};
    Check((await via.GetAsync(all.TestUrl)).StatusCode==HttpStatusCode.NoContent,"global forwarding");
    for(int retry=0;retry<100&&all.Pending>0;retry++)await Task.Delay(20);
    var before=all.Routes[0].Active;
    var other=all.Lines.First(x=>x!=before);
    var count=before.Q.History.Length;var otherCount=other.Q.History.Length;
    var originalUrl=all.TestUrl;
    all.TestUrl="http://192.0.2.1/timing";
    all.SpeedUrl="http://192.0.2.1/fixture.bin";
    foreach(var kind in new[]{"tcp","first","standard","download"}){
     await all.Benchmark(other,kind);
     Check(other.Bench.Error=="",kind+" "+other.Bench.Error);
    }
    file.WriteLine($"fixture first={other.Bench.First} ms unified={other.Q.DisplayMs} ms TCP={other.Bench.Tcp} ms");
    Check(other.Bench.First>=165&&other.Q.DisplayMs>0&&other.Q.DisplayMs<other.Bench.First&&other.Bench.Tcp>0&&other.Bench.Speed>0,"timing and body measurement");
    Check(other.Bench.Bytes==Engine.SpeedBytes,"download bytes");
    for(int attempt=0;attempt<10;attempt++){
     var cancelledDownload=all.Benchmark(other,"download");all.CancelBenchmark();await cancelledDownload;
     Check((await all.Api.GetFromJsonAsync<JsonElement>("proxies/BENCH")).GetProperty("now").GetString()=="REJECT","immediate cancel reset "+attempt);
    }
    file.WriteLine("10 immediate download cancellations reset BENCH PASS");
    Check(other.Bench.DownloadState=="已取消"&&other.Bench.Speed==null&&!all.ReduceProbes,"clear stale download");
    all.ObserveTraffic(1024*1024);Check(all.ReduceProbes,"busy link");
    var job=all.Benchmark(other,"standard");all.CancelBenchmark();await job;
    Check(!all.SpeedBusy&&other.Bench.Error.Contains("取消")&&other.Q.History.Length==otherCount&&all.Routes[0].Active==before,"cancel and keep active");
    Check((await all.Api.GetFromJsonAsync<JsonElement>("proxies/BENCH")).GetProperty("now").GetString()=="REJECT","reset benchmark");
    file.WriteLine("private benchmark, median, cancellation, 8 MiB and active route PASS");
    all.TestUrl=originalUrl;
    Check(all.Rescan(new(){other.Id,"absent"})==1,"scoped probe count");
    for(int retry=0;retry<150&&all.Scanning;retry++)await Task.Delay(20);
    Check(!all.Scanning&&before.Q.History.Length==count&&other.Q.History.Length==otherCount+1&&all.Routes[0].Active==before,"scoped probe isolation");
    file.WriteLine("scoped probe, active line unchanged PASS");
    file.WriteLine("global forwarding PASS");
    var group=all.Routes[0];
    for(int i=0;i<3;i++)before.Q.Add(0,DateTime.UtcNow,true);
    await all.Decide(group);
    Check(!group.Paused&&group.Active==before&&before.Q.Failures==0,"successful last retry should preserve route");
    all.TestUrl="http://192.0.2.1/check-ip"; // Local fixture returns 200 instead of the required 204.
    all.Alternate="http://192.0.2.2/check-ip";
    for(int i=0;i<3;i++)before.Q.Add(0,DateTime.UtcNow,true);
    await all.Decide(group);
    all.TestUrl=originalUrl;
    Check(group.Paused,"group failed to pause");
    try{using var blocked=await via.GetAsync(all.TestUrl);Check(!blocked.IsSuccessStatusCode,"pause forwarded traffic");}
    catch(HttpRequestException){}
    for(int i=0;i<5;i++){
     await all.Probe(before);await all.Decide(group);
     Check(group.Paused==(i<4),"recovery threshold");
    }
    Check((await via.GetAsync(all.TestUrl)).StatusCode==HttpStatusCode.NoContent,"forward after pause");
    file.WriteLine("real core REJECT pause, five successful probes and resume PASS");
    var ids51=new[]{before.Id,other.Id};
    var active51=group.Active;
    await all.RunSpeedQueue(ids51,()=>all.CancelSpeedQueue(),quick:true);
    var stopped51=JsonSerializer.SerializeToElement(all.SpeedState());
    Check(stopped51.GetProperty("cancelled").GetBoolean()&&!stopped51.GetProperty("running").GetBoolean()&&!all.SpeedBusy,"cancel queue");
    await all.RunSpeedQueue(ids51,()=>all.CancelBenchmark(),quick:true);
    var interrupted=JsonSerializer.SerializeToElement(all.SpeedState());
    Check(interrupted.GetProperty("interrupted").GetBoolean()&&!interrupted.GetProperty("cancelled").GetBoolean()&&!all.SpeedBusy,"network interruption is not a user cancellation");
    await all.RunSpeedQueue(ids51,()=>{},quick:true);
    var done51=JsonSerializer.SerializeToElement(all.SpeedState());
    Check(!done51.GetProperty("cancelled").GetBoolean()&&!done51.GetProperty("running").GetBoolean()&&done51.GetProperty("done").GetInt32()==2&&!all.SpeedBusy&&group.Active==active51,"queue rerun");
    var independent=all.LastResults(1);
    var snapshot=JsonSerializer.Serialize(independent);
    for(int repeat=0;repeat<5;repeat++){
     await all.RunSpeedQueue(ids51,()=>{},quick:true);
     Check(JsonSerializer.SerializeToElement(all.LastResults(1)).GetProperty("rows").EnumerateObject().Count()==2,"queue lost a result");
     Check(snapshot==JsonSerializer.Serialize(independent),"prior queue snapshot mutated");
    }
    snapshot=JsonSerializer.Serialize(all.LastResults(1));
    await all.Benchmark(other,"standard");
    Check(snapshot==JsonSerializer.Serialize(all.LastResults(1))&&JsonSerializer.SerializeToElement(all.LastResults(1)).GetProperty("rows").EnumerateObject().Count()==2,"independent queue snapshot");
    file.WriteLine("queue cancellation, interruption, repeat, snapshot, idle and active route PASS");
   }
   using var e=new Engine(p,file.WriteLine){NetworkAvailable=()=>true,CheckUrl="http://192.0.2.1/check-ip",TestUrl="http://192.0.2.1/generate_204",Alternate="http://192.0.2.2/generate_204"};
   file.WriteLine("start core");
   await e.Start().WaitAsync(TimeSpan.FromSeconds(14));
   using(var db=new MaxMind.Db.Reader(Store.FileOf("Country.mmdb"))){
    var place=UdpInfo.Country(db,"114.114.114.114");
    file.WriteLine("offline region "+place);
    Check(place.EndsWith("CN"),"country data");
   }
   Check(UdpInfo.Normalize("192.168.1.1")==""&&UdpInfo.Normalize("::ffff:8.8.8.8")=="8.8.8.8","normalize");
   var config=await e.Api.GetFromJsonAsync<JsonElement>("configs");
   file.WriteLine("tun field "+(config.TryGetProperty("tun",out var desc)?desc.GetRawText().Substring(0,Math.Min(160,desc.GetRawText().Length)):"missing"));
   Check(Engine.Verified(config,false,false),"TUN defaults off");
   var enabled=JsonSerializer.SerializeToElement(new{tun=Engine.TunConfig(true)});
   Check(Engine.Verified(enabled,true,true)&&!Engine.Verified(enabled,false,true),"TUN result check");
   file.WriteLine("UDP and TUN config PASS");
   file.WriteLine("warm");
   await e.Warm().WaitAsync(TimeSpan.FromSeconds(12));var r=e.Routes[0];var old=r.Active;
   if(old==null){file.WriteLine(await e.Api.GetStringAsync("proxies/L1"));throw new Exception("no initial");}
   using(var inspect=new HttpClient(new HttpClientHandler{Proxy=new WebProxy("http://127.0.0.1:"+e.Port)}){Timeout=TimeSpan.FromSeconds(4)}){
    Check((await inspect.GetAsync("http://exact.example.com/generate_204")).StatusCode==HttpStatusCode.NoContent,"custom exact main");
    foreach(var url in new[]{"http://blocked.example.com/generate_204","http://192.0.2.40/generate_204"}){
     try{using var blocked=await inspect.GetAsync(url);Check(!blocked.IsSuccessStatusCode,"custom reject failed");}
     catch(HttpRequestException){}
    }
    var activeRules=(await e.Api.GetFromJsonAsync<JsonElement>("rules")).GetProperty("rules").EnumerateArray().ToList();
    Check(activeRules.Count(x=>x.GetProperty("proxy").GetString()=="REJECT")==3,"custom rule count");
    file.WriteLine("custom Mihomo forwarding and reject PASS");
   }
   var standby=e.Lines.First(x=>x!=old);
   for(int i=0;i<2;i++){
    var result=await e.CheckExit(0,e.Lines[i]);
    var expected="198.51.100."+(((IPEndPoint)(i==0?primary:backup).LocalEndpoint).Port%250+1);
    Check(result==expected&&r.Active==old,"exit routing");
   }
   var aiRoute=e.Routes.Single(x=>x.Key=="AI");
   await e.Select(aiRoute,standby);
   using(var referenceClient=new HttpClient(new HttpClientHandler{Proxy=new WebProxy("http://127.0.0.1:"+e.ReferencePort)})){
    var result=await referenceClient.GetStringAsync(e.CheckUrl);
    Check(result=="198.51.100."+(((IPEndPoint)(standby.Id=="L1"?primary:backup).LocalEndpoint).Port%250+1)&&r.Active==old,"split reference listener");
   }
   using(var testMain=new HttpClient(new HttpClientHandler{Proxy=new WebProxy("http://127.0.0.1:"+e.MainProbePort)})){
    var result=await testMain.GetStringAsync(e.CheckUrl);
    Check(result=="198.51.100."+(((IPEndPoint)(old.Id=="L1"?primary:backup).LocalEndpoint).Port%250+1),"UDP reference must use MAIN");
   }
   await e.Select(aiRoute,old);
   file.WriteLine("independent AI routing PASS");
   old.Exit=standby.Exit="198.51.100.1";e.MarkDuplicates();
   Check(!old.Excluded&&standby.Duplicate=="出口重复","exit dedup");
   p.Exclude.Clear();p.Exclude.Add("入口重复");
   standby.Entry=old.Entry;e.MarkDuplicates();Check(standby.Duplicate=="入口重复","entry dedup");
   standby.Entry=null;e.MarkDuplicates();Check(!standby.Excluded,"unknown entry filtered");
   file.WriteLine("exit route and duplicate checks PASS");
    await e.Manual(old,false);await e.Manual(standby,true);
    e.ResumeAuto();
   (old.Id=="L1"?primary:backup).Stop();
   for(int i=1;i<=3;i++){
    await e.Probe(old);await e.Decide(r);
    file.WriteLine(i+" failures "+old.Q.Failures+" active "+r.Active.Id);
     if(old.Q.Failures!=(i==3?4:i)||(r.Active==old)!=(i<3))throw new Exception("wrong change");
   }
   using var client=new HttpClient(new HttpClientHandler{Proxy=new WebProxy("http://127.0.0.1:"+e.Port)}){Timeout=TimeSpan.FromSeconds(6)};
   using var res=await client.GetAsync(e.TestUrl);
   if(res.StatusCode!=HttpStatusCode.NoContent)throw new Exception("forward failed");
   if(r.Pinned!=null||r.PreferredBackup!=old||r.Active!=standby)throw new Exception("priority not cleared");
   var summary=await e.Traffic(false);
   Check(summary.TryGetProperty("count",out _)&&!summary.TryGetProperty("connections",out _),"compact snapshot");
   using(var mismatch=await e.Api.GetAsync("proxies/"+standby.Id+"/delay?timeout=4000&expected=204&strict=1&url="+Uri.EscapeDataString(e.CheckUrl))){
    Check(mismatch.StatusCode==HttpStatusCode.ServiceUnavailable,"unexpected HTTP 200 counted as successful 204");
   }
   file.WriteLine("compact snapshot and strict HTTP check PASS");
   cancel.Cancel();await e.Traffic();
   file.WriteLine("PASS");
  }catch(Exception ex){file.WriteLine(ex.GetType()+" "+(ex.GetType()==typeof(Exception)||ex is InvalidDataException?ex.Message:"")+" "+ex.StackTrace);Environment.ExitCode=1;}
 }
}
