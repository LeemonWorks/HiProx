const assert=require('node:assert/strict'),vm=require('node:vm')
const script=require('./bundle.cjs')().split('<script>')[1].split('</script>')[0]
const elements={},sent=[],keyHandlers=[]
const handlers={},timers=new Map()
let timerId=0,randomByte=0
const ctx=vm.createContext({
 MutationObserver:class{disconnect(){}observe(){}},Node:{TEXT_NODE:3},scrollTo(){},
 setTimeout(fn,ms){timers.set(++timerId,{fn,ms});return timerId},clearTimeout(id){timers.delete(id)},
 fireReadTimeout(){
  const [id,{fn}]=[...timers].reverse().find(([,timer])=>timer.ms===5000)
  timers.delete(id)
  fn()
 },
 crypto:{getRandomValues:bytes=>bytes.fill(++randomByte)},
 Option:class{constructor(label,value){this.value=value;this.outerHTML='<option>'+label+'</option>'}},
 document:{
  body:{style:{}},
  getElementById(id){
   const doc=this
    return elements[id]??={value:'',dataset:{},attributes:{},isConnected:true,focus(){doc.activeElement=this},
     getAttribute(name){return this.attributes[name]??null},setAttribute(name,value){this.attributes[name]=value},
      select(){},querySelectorAll(){return []},replaceChildren(node){this.data=node}}
  },
  querySelectorAll(){return Object.keys(elements).filter(k=>/^website\d+$/.test(k)&&elements[k].checked).map(id=>({id}))},
   querySelector(selector){return selector==='.app-update-entry'?null:{focus(){}}},
  createElement(){return {setAttribute(){}}},
   addEventListener(type,handler){
    if(type==='keydown')keyHandlers.push(handler)
    ;(handlers[type]??=[]).push(handler)
   }
 },
 window:{addEventListener(){},chrome:{webview:{addEventListener(){},postMessage(m){sent.push(m)}}}},
 assert,sent,keyHandlers,handlers
})
ctx.window=Object.assign(ctx,ctx.window);vm.runInContext(script,ctx)
vm.runInContext(`
d={dead:false,on:true,active:'L1',settings:{Interval:15,Exclude:[],Keywords:''},areas:['日本'],sources:[{remark:'A <B>',name:'Verge 1',usage:'剩余流量 1 GiB'}],health:{history:[],results:[],reference:true,interval:30,webChanges:0,apiChanges:0,refChanges:0}}
lines=[{name:'日本 <one>',region:'日本',id:'L1',sourceIndex:0,source:'Verge 1',ms:601,ready:true,type:'ss',age:3}]
index.L1=lines[0]
d.websites={interval:30,running:false,sites:['Claude','ChatGPT','Gemini','Google','YouTube','GitHub','X','Wikipedia','Bing','Microsoft'].map((name,i)=>({name,host:i?'example'+i+'.com':'claude.ai',age:3,time:'08:30:01',selected:true,result:{State:i===1?'访问受限':'已响应',Code:i===1?403:200,Ms:167}}))}
assert.equal(new Set(websites().match(/data:image[^"]+/g)).size,10)
assert.match(diagnostics(),/site-logo/)
siteSettings();assert.equal(($('modal').innerHTML.match(/site-logo/g)||[]).length,10);hide()
const testSite=d.websites.sites[0]
testSite.age=61;d.websites.interval=0;assert.doesNotMatch(websites(),/结果已过期/)
d.websites.interval=30;testSite.age=60;assert.doesNotMatch(websites(),/结果已过期/)
testSite.age=61;siteDetail(testSite.host);assert.match($('modal').innerHTML,/结果已过期/)
testSite.age=3;testSite.pending=true;d.websites.running=true;d.websites.single=testSite.host
updateSiteDetail();assert.equal($('siteRetry').disabled,true);assert.match($('siteReport').innerHTML,/检测中 · 上次/);assert.match(websites(),/单站复测中/)
 d.websites.running=false;testSite.pending=false;d.websites.single=null
 assert.match(claySites(),/上次检测<\\/span> 08:30:01/)
 assert.match(websites(),/上次检测<\\/span> 08:30:01/)
 assert.doesNotMatch(siteLastCheck(siteReading({age:-1}).stamp),/undefined|NaN/)
testSite.result={Code:302,Ms:1205,State:'跳转'};updateSiteDetail();assert.equal($('siteRetry').disabled,false);assert.match($('siteReport').innerHTML,/HTTP 302/)
assert.match(websites(),/8 成功 · 1 跳转 · 1 需关注/);assert.match(websites(),/medium">1205 ms/)
testSite.result={Code:200,Ms:167,State:'已响应'};hide()
assert.equal((websites().match(/site-name/g)||[]).length,10)
assert.ok(home().indexOf('路由模式')<home().indexOf('常用服务'))
assert.match(websites(),/167 ms/);assert.match(websites(),/访问受限/)
d.websites.sites[0].age=100;assert.match(websites(),/结果已过期/)
d.websites.sites[1].selected=false;assert.doesNotMatch(websites(),/ChatGPT/)
d.websites.running=true;d.websites.sites[2].pending=true;assert.ok(websites().includes("检测中 8/9"))
d.websites.running=false;siteDetail('claude.ai');assert.match($('modal').innerHTML,/HTTP 200/);hide()
siteSettings();selectSites(false);$('website0').checked=true;$('sitePeriod').value='60';saveSites()
header()
assert.match($('hdr').innerHTML,/诊断/)
assert.match(home(),/主线路出口 IP/);assert.doesNotMatch(home(),/Claude 出口/)
d.mainExit={kind:'Same',at:'2026-12-29T08:30:01Z',ip:'192.0.2.10'}
const exitRow=home().match(/class="row under exit-only"[^]*?<\\/button>/)[0]
assert.match(exitRow,/最近两次检测的出口 IP 相同/)
assert.match(exitRow,/上次检测<\\/span> \\d/)
assert.doesNotMatch(exitRow,/自定义规则|区别说明|服务分流/)
assert.match(controlStrip(),/代理模式[^]*modeHelp\\(\\)/)
assert.match(home(),/线路质量[^]*routing\\(\\)/)
delete d.mainExit
assert.match($('hdr').innerHTML,/aria-label="规则"/)
assert.match(home(),/线路质量/)
switch51('L1')
assert.match($('modal').innerHTML,/继续使用当前策略/)
hide(true)
assert.equal(sent.at(-1).op,'manual')
pin51('L1')
assert.match($('modal').innerHTML,/不会自动换线/)
hide(true)
assert.equal(sent.at(-1).op,'pin')
assert.match(actionsR(),/调整首页/)
homeWidgets()
assert.match($('modal').innerHTML,/保存首页/)
assert.match($('layoutList').innerHTML,/widgetroute/)
hide()
const originalLayout=d.ui
d.ui={...d.ui,Layout:'sites mode health',LayoutChosen:true}
assert.doesNotMatch(home(),/线路质量/)
d.ui=originalLayout
d.tun=false;d.elevated=false;d.tunService='未安装'
tunDialog()
assert.match($('modal').innerHTML,/授权安装并开启/)
assert.doesNotMatch($('modal').innerHTML,/右键 EXE/)
hide()
d.tunService='运行中'
tunDialog()
assert.match($('modal').innerHTML,/确认开启/)
hide()
page='rules';d.rules=[];editingRules=[{Type:'DOMAIN',Value:'abc.example.com',Action:'MAIN',Enabled:true},{Type:'DOMAIN-SUFFIX',Value:'example.com',Action:'REJECT',Enabled:true}]
rulesChanged();assert.match(rulesView(),/abc.example.com/);moveRule(1,-1);assert.equal(editingRules[0].Action,'REJECT')
ruleHost='abc.example.com';requestRules('check');receive({kind:'rulePreview',id:ruleId,warnings:['覆盖'],current:'未匹配',result:'命中第 1 条'})
assert.equal($('ruleCurrent').textContent,'未匹配');assert.match($('ruleDraft').textContent,/第 1 条/);assert.match($('ruleAlerts').innerHTML,/覆盖/)
editRule(-1);assert.match($('modal').innerHTML,/匹配方式/);hide();restoreRules();assert.equal(ruleDirty,false);page='home'
 lineExtrasR();assert.match($('modal').innerHTML,/400/);hide()
 routing();assert.match($('modal').innerHTML,/dialog-footer[^]*取消[^]*保存并验证/);hide()
 filters();assert.match($('modal').innerHTML,/dialog-footer[^]*clearExPrompt/)
 draft.add('地区/日本');$('words').value='test'
 reviewClearEx(true);assert.equal(document.activeElement,$('clearExCancel'))
 for(const handler of keyHandlers)handler({key:'Escape',preventDefault(){}})
 assert.equal(activeDialog,'filters');assert.equal(draft.size,1);assert.equal($('words').value,'test')
 reviewClearEx(true);clearEx();assert.equal(draft.size,0);assert.equal($('words').value,'');hide()
 const beforeClear=sent.length
 clearHistory();assert.equal(document.activeElement,$('dialogCancel'));hide()
 assert.equal(sent.length,beforeClear)
 clearHistory();hide(true);assert.equal(sent.at(-1).op,'clearHistory')
  showLineReport('L1')
  const report={id:'L1',request:sent.at(-1).request,generation:d.generation,entries:[],observations:2,n:0,sites:0}
  const reportBody=$('lineReportBody'),lineReadStart=sent.length
  fireReadTimeout()
  assert.match(reportBody.innerHTML,/读取线路稳定性本地记录超时/)
  reportResult({...report,day:0})
  assert.match(reportBody.innerHTML,/重试读取/)
  readLineReport();readLineReport()
  assert.deepEqual(Array.from(sent.slice(lineReadStart),m=>m.op),['stability'])
  assert.doesNotMatch(reportBody.innerHTML,/超时/)
  reportResult({...report,day:9})
  assert.match(reportBody.innerHTML,/正在读取/)
  report.request=sent.at(-1).request
  reportResult({...report,id:'L2'})
  reportResult({...report,generation:-1})
  assert.match(reportBody.innerHTML,/正在读取/)
  reportResult({...report,day:0})
  assert.match(reportBody.innerHTML,/24 小时内变化 0 次/)
  assert.doesNotMatch(reportBody.innerHTML,/undefined|7 天内|频繁变化|超时/)
  hide();showLineReport('L1')
  reportResult({...report,request:sent.at(-1).request,week:0})
  assert.match(reportBody.innerHTML,/7 天内 0 次/)
  assert.doesNotMatch(reportBody.innerHTML,/24 小时内/)
  hide();showLineReport('L1');hide()
  reportResult({...report,day:0})
  assert.equal(activeDialog,'')
  assert.equal($('modal').innerHTML,'')
 const strategyForm=$('strategy-form'),strategyThreshold=$('strategy-FailoverFailures')
 strategyForm.elements={Mode:{value:'manual'}}
 strategyThreshold.value='1'
 $('strategy-DownloadMinutes').value='0'
 d.strategy={Mode:'stable',FailoverFailures:3}
 lines[0].confirmed=2;lines[0].testing=true
 strategyDialog()
 assert.match($('strategy-status').textContent,/稳定优先 · 修改待保存/)
 assert.equal($('strategy-progress').max,3)
 assert.match($('strategy-failureCount').textContent,/2 \\/ 3/)
 assert.equal($('strategy-probe').textContent,'主线路正在探测')
 d.changing=true;refreshStrategy()
 assert.equal($('strategy-probe').textContent,'正在验证或切换')
 d.changing=false;delete d.strategy;delete lines[0].confirmed;delete lines[0].testing;hide()
const initialUi=d.ui
d.ui={Fast:200,Good:500,Slow:800}
assert.match(latency({ms:190}),/rank4/)
assert.match(latency({ms:800}),/rank2/)
d.ui=initialUi
assert.equal(standardMs({ms:44,history:[501,571,530]}),44)
assert.match(subs(),/1 GiB/)
assert.match(settings(),/服务出口监测/);assert.doesNotMatch(settings(),/Claude 出口/)
assert.match(diagnostics(),/尚未检测/)
d.pathKey='a';d.global=true;d.system=false;d.tun=true
assert.match(home(),/服务分流暂停/);assert.match(home(),/开启系统代理/);assert.match(home(),/TUN 已开启/)
d.udp={key:'a',comparisons:[{family:'IPv4',addresses:['1.1.1.1'],reference:'8.8.8.8',direct:''}],places:{'1.1.1.1':'澳大利亚'},time:'13:00:00'}
assert.match(diagnostics(),/可能泄露/);assert.match(diagnostics(),/澳大利亚/)
d.udp.direct=true;d.udp.comparisons[0].direct='1.1.1.1'
assert.match(diagnostics(),/检测到直连 IP 暴露/)
d.pathKey='b';assert.ok(!diagnostics().includes('1.1.1.1'))
d.global=false;d.tun=false;d.system=true
d.health.results=[{Host:'claude.ai',Ip:'192.0.2.1',Ms:57,Region:'JP'},{Host:'api.anthropic.com',State:'访问受限'},{Host:'www.cloudflare.com',Ip:'192.0.2.2'}]
d.health.history=[{host:'claude.ai',route:'<img>',ip:'192.0.2.1',kind:'出口变化'}]
const html=diagnostics()
for(let s of ['访问受限','192.0.2.1','192.0.2.2','&lt;img&gt;','网页线路参考'])assert.ok(html.includes(s))
assert.ok(!html.includes('<img>'))
configureHealth()
assert.ok($('modal').innerHTML.includes('reference'))
assert.match(subs(),/无订阅链接/)
d.sources[0].remote=true;d.generation=10
assert.match(subs(),/查看与分享/)
showShare(0)
assert.ok(!$('modal').innerHTML.includes('example.invalid'))
askShare('show')
const reply={generation:10,kind:'share',index:0,action:'show',token:requestId,data:'https://example.invalid/?token=a+b%3D&x=1'}
receive({...reply,generation:9})
assert.equal($('secret').data,undefined)
receive(reply)
assert.equal($('secret').data.value,reply.data)
receive({kind:'conceal'})
assert.equal($('secret').textContent,'')
assert.equal($('maskAction').hidden,true)
askShare('qr')
receive({...reply,action:'qr',token:requestId,data:'abc'})
assert.equal($('secret').data.src,'data:image/png;base64,abc')
askShare('copy');hide()
assert.equal(activeDialog,'')
editRemark(0);$('remark').value=' 工作 ';saveRemark(0)
for(const [i,ms] of [80,81,151,251,401].entries())assert.ok(latency({ms}).includes('rank'+(5-i)))
sync=(el,src)=>{el.innerHTML=src.innerHTML}
search='A';list();assert.match($('list').innerHTML,/A &lt;B&gt;/)
search='XXX';list();assert.match($('list').innerHTML,/没有符合/)
search=''
d.sources.push({name:'Verge 2',remark:'A <B>'})
lines.push({...lines[0],id:'L2',sourceIndex:1,source:'Verge 2',favorite:true},{...lines[0],id:'L3',sourceIndex:1,excluded:true})
sourcePick=1;list();assert.match($('list').innerHTML,/data-id="L2"/);assert.doesNotMatch($('list').innerHTML,/data-id="L1"/)
assert.match($('list').innerHTML,/src1/);assert.match(home(),/src0/);assert.match(subs(),/src1/);assert.match(linesView(),/按订阅筛选/)
area=-1;list();assert.match($('list').innerHTML,/data-id="L3"/);assert.doesNotMatch($('list').innerHTML,/data-id="L2"/)
area=-2;list();assert.match($('list').innerHTML,/data-id="L2"/)
area=0;search='Verge 2';list();assert.match($('list').innerHTML,/data-id="L2"/)
sourcePick=0;list();assert.match($('list').innerHTML,/没有符合/);assert.equal(d.active,'L1')
assert.doesNotMatch(sourceChip(1),/<B>/)

// A fresh install has no live engine and no subscriptions. Use the dock's
// actual click handler so the test exercises the same entry point as WebView.
const demoSupportUrl='https://afdian.com/a/HiProx_fictional-test_381'
assert.equal(downloadValue({speed:0.018}),'0.018 MB/s')
assert.equal(downloadValue({downloadState:'中断',speed:1}),'中断')
assert.equal(downloadValue({speedTest:'download'}),'采样中')
assert.match(benchmarkReadings({bench:{failed:true,sampleNote:'两个测速源均在限流'}}),/测速源限流，下载未确认/)
assert.match(benchmarkTraffic(),/仅代表到该测速源/)
const startupMessages=sent.length
receive({...d,generation:11,dead:true,on:false,system:false,sources:[],lines:null,supportUrl:demoSupportUrl})
 assert.equal(page,'home')
 assert.equal(activeDialog,'')
 assert.match($('foot').innerHTML,/onclick="runtimeDetails\\(\\)"/)
 assert.equal($('foot-core-name').textContent,'HiProx Core')
 assert.equal($('foot-status').textContent,'未运行')
 assert.equal($('foot-port').getAttribute('aria-disabled'),'true')
 assert.doesNotMatch($('app').innerHTML,/支持作者/)
 assert.match($('app').innerHTML,/添加来源[^]*等待线路验证[^]*开启流量接管/)
assert.equal(sent.length,startupMessages)
delete d.supportUrl
const dockClick=$('hdr').innerHTML.match(/<nav[^>]*>.*?<button[^>]*onclick="([^"]+)"[^>]*aria-label="订阅"/)?.[1]
assert.equal(dockClick,"go('subs')")
eval(dockClick)
assert.match($('app').innerHTML,/添加线路来源/)
for(const action of ["addSource()"]){
 assert.ok($('app').innerHTML.includes('onclick="'+action+'"'))
}
assert.match($('hdr').innerHTML,/aria-label="订阅" aria-current="page"/)
addSource();assert.match($('modal').innerHTML,/HTTPS 订阅地址/)
$('inPreview').parentElement={children:[]}
receive({...d,busy:true})
const previewRequest=++intakeSeq
receive({kind:'intake',request:previewRequest,data:{rows:[{name:'Fixture',type:'http'}],errors:[],token:'local-preview'}})
assert.match($('inPreview').innerHTML,/确认导入 1 个节点/)
assert.equal($('inCommit').disabled,true)
const beforeCommit=sent.length
commitIntake()
assert.equal(sent.length,beforeCommit)
assert.equal(intakeSeq,previewRequest)
receive({...d,busy:false})
assert.equal($('inCommit').disabled,false)
commitIntake()
commitIntake()
receive({...d,busy:true})
commitIntake()
assert.equal(sent.length,beforeCommit+1)
const localCommit=sent.at(-1)
assert.equal(localCommit.op,'commitImport')
assert.equal(localCommit.token,'local-preview')
assert.equal($('inCommit').disabled,true)
receive({kind:'intake',request:localCommit.request,data:{done:true}})
assert.equal(activeDialog,'')
receive({...d,busy:false})
showSubscriptionPreview({token:'protected-preview',reports:[],protectedDrop:true})
$('inAcceptDrop').checked=false
syncIntakeCommit()
assert.equal($('inCommit').disabled,true)
const beforeProtected=sent.length
commitIntake()
assert.equal(sent.length,beforeProtected)
$('inAcceptDrop').checked=true
syncIntakeCommit()
commitIntake()
const updateCommit=sent.at(-1)
assert.equal(updateCommit.acceptDrop,true)
receive({kind:'intake',request:updateCommit.request,data:{error:'请先结束测速或站点检测。'}})
assert.equal($('inError').textContent,'请先结束测速或站点检测。')
assert.equal($('inCommit').disabled,false)
hide()
 assert.match(settings(),/HiProx 5\\.1\\.2 · Windows/)

const settingsApp=$('app')
go('settings')
const settingsHtml=settingsApp.innerHTML
 assert.match(settingsHtml,/当前版本：HiProx 5\\.1\\.2/)
assert.ok(settingsHtml.indexOf('设置</h1>')<settingsHtml.indexOf('软件更新'))
assert.ok(settingsHtml.indexOf('软件更新')<settingsHtml.indexOf('备份与恢复'))
assert.match(settingsHtml,/GitHub Releases/)

const supportStart=sent.length
for(const url of [undefined,null,'',123,'http://afdian.com/a/demo','https://afdian.com.evil.invalid/a/demo',
 'https://afdian.com/a/','https://afdian.com/a/demo/','https://afdian.com/a/demo?q=1',
 'https://afdian.com/a/demo#fragment','https://afdian.com/a/示例',demoSupportUrl+'\\n']){
 d.supportUrl=url
 assert.doesNotMatch(settings(),/支持作者/)
 showSupport()
 assert.equal(activeDialog,'')
}
receive({...d,supportUrl:demoSupportUrl})
assert.equal(activeDialog,'')
assert.match($('supportEntry').innerHTML,/支持作者/)
const supportClick=settings().match(/class="outline support-button" onclick="([^"]+)"[^>]*><svg[^>]*aria-hidden="true"[^>]*>.*?<\\/svg>支持作者/)[1]
eval(supportClick)
const supportDialog=$('modal').innerHTML
assert.equal(activeDialog,'support')
 for(const text of [demoSupportUrl,'外部浏览器','<span>加个蛋 · ¥5</span>','<span>请杯咖啡 · ¥15</span>','<span>加份夜宵 · ¥30</span>',
  '赞助一次，开心一次。在爱发电选 1 个月即可，不自动续费。',
 '<div class="support-fuel"><div class="support-art" aria-hidden="true"></div><div><strong>给作者加个蛋？</strong><p>线路有备用，作者只有一个。<br>偶尔也得补充一下蛋白质。</p></div></div>',
 '<p class="support-note">自愿赞助用于 HiProx 的开发与维护。赞不赞助，功能都一样。这里不提供线路或订阅。</p>']){
 assert.ok(supportDialog.includes(text))
}
assert.doesNotMatch(supportDialog,/href=/)
const supportClose=supportDialog.match(/onclick="([^"]+)"[^>]*aria-label="关闭"/)[1]
eval(supportClose)
assert.equal(activeDialog,'')
eval(supportClick)
for(const handler of keyHandlers)handler({key:'Escape',preventDefault(){}})
assert.equal(activeDialog,'')
assert.equal(sent.length,supportStart)
eval(supportClick)
 const supportLater=$('modal').innerHTML.match(/<div class="dialog-actions dialog-footer"><button[^>]*class="outline" onclick="([^"]+)"[^>]*>下次一定/)[1]
eval(supportLater)
assert.equal(activeDialog,'')
assert.equal(sent.length,supportStart)
eval(supportClick)
eval(supportDialog.match(/onclick="([^"]+)"[^>]*>打开爱发电主页/)[1])
eval(supportDialog.match(/onclick="([^"]+)"[^>]*>复制链接/)[1])
assert.equal(JSON.stringify(sent.slice(supportStart)),JSON.stringify([
 {op:'supportOpen',generation:d.generation},
 {op:'supportCopy',generation:d.generation}
]))
receive({...d,supportUrl:''})
assert.equal(activeDialog,'')
assert.equal($('supportEntry').innerHTML,'')
assert.equal(sent.length,supportStart+2)

 const updateClick=(html,label)=>html.match(new RegExp('onclick="([^"]+)"[^>]*>'+label))[1]
 const pickClick=updateClick(settingsHtml,'检查更新')
 const manualClick=updateClick(settingsHtml,'手动下载')
 assert.equal(manualClick,"send('appUpdateManual')")
 assert.match(settingsHtml,/最新正式发布页.*HiProx-Setup\\.exe.*修复同版本/)
 const modernUpdateState=d
 const updateEntry={innerHTML:''}
 Object.defineProperty(updateEntry,'outerHTML',{set(){throw Error('Update controls were replaced')}})
 const queryBeforeUpdate=document.querySelector,createBeforeUpdate=document.createElement
 document.querySelector=selector=>selector==='.app-update-entry'?updateEntry:queryBeforeUpdate()
 document.createElement=tag=>tag==='div'?{setAttribute(){},
  get innerHTML(){return this.firstElementChild?.innerHTML},
  set innerHTML(html){this.firstElementChild={innerHTML:html}}
 }:createBeforeUpdate()
 const manualButton=$('appUpdateManual')
 manualButton.focus()
 const retryStart=sent.length
 receive({...d,updateFailed:true})
 assert.match(updateEntry.innerHTML,/更新失败，请重试。/)
 assert.equal(document.activeElement,manualButton)
 const retryClick=updateClick(updateEntry.innerHTML,'重试更新')
 assert.equal(retryClick,pickClick)
 eval(retryClick);eval(retryClick)
 assert.match(updateEntry.innerHTML,/aria-disabled="true"[^>]*>重试更新/)
 receive({...d,busy:true,downloading:true,updateStatus:'正在下载 52%'})
 assert.match(updateEntry.innerHTML,/aria-disabled="true"[^>]*>检查中…/)
 assert.match(updateEntry.innerHTML,/role="status">正在下载 52%/)
 eval(retryClick)
 eval(updateClick(updateEntry.innerHTML,'手动下载'))
 assert.deepEqual(Array.from(sent.slice(retryStart),m=>m.op),['appUpdatePick','appUpdateManual'])
 assert.equal(JSON.stringify(sent.at(-1)),JSON.stringify({op:'appUpdateManual',generation:d.generation}))
 receive({...d,busy:false,downloading:false,updateStatus:'<失败>'})
 assert.match(updateEntry.innerHTML,/role="status">&lt;失败&gt;/)
 assert.match(updateEntry.innerHTML,/aria-disabled="false"[^>]*>重试更新/)
 assert.equal(document.activeElement,manualButton)
 receive({...d,updateReady:true})
 assert.equal(updateClick(updateEntry.innerHTML,'安装并重启'),pickClick)
 assert.doesNotMatch(updateEntry.innerHTML,/>重试更新/)
 assert.equal(updateClick(updateEntry.innerHTML,'手动下载'),manualClick)

 const legacyStart=sent.length
 receive({...modernUpdateState,legacyBuild:true,updateReady:false,updateStatus:''})
 const legacyEntry=appUpdateEntry()
 assert.match(legacyEntry,/HiProx-Setup\\.exe.*修复同版本/)
 assert.doesNotMatch(legacyEntry,/Win7 x64|>打开 GitHub 发布页/)
 assert.equal(updateClick(legacyEntry,'手动下载'),manualClick)
 eval(updateClick(legacyEntry,'检查更新'))
 receive({...d,downloading:true})
 assert.match(appUpdateEntry(),/aria-disabled="true"[^>]*>检查中…/)
 receive({...d,downloading:false,updateReady:true,updateStatus:'发现新版本 5.0.1，请前往 GitHub 下载统一安装包 HiProx-Setup.exe，运行安装包即可升级。'})
 const legacyReady=appUpdateEntry()
 assert.match(legacyReady,/发现新版本 5\\.0\\.1.*统一安装包 HiProx-Setup\\.exe/)
 assert.doesNotMatch(legacyReady,/安装并重启/)
 assert.equal(activeDialog,'')
 assert.equal(sent.length,legacyStart+1)
 eval(updateClick(legacyReady,'打开 GitHub 发布页'))
 eval(updateClick(legacyReady,'手动下载'))
 assert.deepEqual(Array.from(sent.slice(legacyStart),m=>m.op),['appUpdatePick','appUpdatePick','appUpdateManual'])
 receive(modernUpdateState)
 assert.match(appUpdateEntry(),/确认后重启安装/)
 assert.equal(updateClick(appUpdateEntry(),'手动下载'),manualClick)
 document.querySelector=queryBeforeUpdate
 document.createElement=createBeforeUpdate

 const queryAllBeforeUpdate=document.querySelectorAll
 const localeSlot=(data,selector)=>({
  isConnected:true,childNodes:[{data,nodeType:Node.TEXT_NODE}],
  matches:selectors=>selectors.includes(selector),hasAttribute:()=>false
 })
 const retryText=localeSlot('重试更新','#app .app-update-entry :is(h2,button,#appUpdateHelp,[role="status"])')
 const manualText=localeSlot('手动下载','#app .app-update-entry :is(h2,button,#appUpdateHelp,[role="status"])')
 const downloadText=localeSlot('正在下载 52%','#app .app-update-entry [role="status"]')
 document.querySelectorAll=()=>[retryText,manualText,downloadText]
 for(const [lang,retry,manual,progress] of [
  ['en','Retry update','Download manually','Downloading 52%'],
  ['tw','重試更新','手動下載','正在下載 52%'],['zh','重试更新','手动下载','正在下载 52%']
 ]){
  setLocale(lang)
  assert.equal(retryText.childNodes[0].data,retry)
  assert.equal(manualText.childNodes[0].data,manual)
  assert.equal(downloadText.childNodes[0].data,progress)
 }
 document.querySelectorAll=queryAllBeforeUpdate

 receive({...d,updateVersion:'5.0.2',releaseNotes:'## 简体中文\\n- **自动复核** <em>说明</em>\\n## English\\nEN'})
 assert.match($('hdr').innerHTML,/openUpdateNotes.*5\.0\.2/)
 assert.match(appUpdateEntry(),/更新说明/)
 receive({...d,releaseNotes:null})
 openUpdateNotes()
 assert.match($('modal').innerHTML,/自动复核.*&lt;em&gt;/)
 assert.doesNotMatch($('modal').innerHTML,/## English|<em>说明/)
 hide()
 receive({...d,updateVersion:null,releaseNotes:''})
 assert.doesNotMatch($('hdr').innerHTML,/openUpdateNotes/)
 const updateStart=sent.length
 receive({...d,updateReady:true,updateFailed:true})
 const pickButton=$('appUpdatePick')
 pickButton.focus()
 eval(updateClick(appUpdateEntry(),'安装并重启'))
 const snapshot=d
 const offer={kind:'appUpdateOffer',current:'5.0.0',version:'5.0.1',path:'https://github.com/LeemonWorks/HiProx/releases',hash:'0123456789abcdef'.repeat(4),token:'token<&"'}
receive(offer)
assert.equal(d,snapshot)
const updateDialog=$('modal').innerHTML
 assert.match(updateDialog,/当前版本：<b>5\\.0\\.0<\\/b> → 新版本：<b>5\\.0\\.1<\\/b>/)
assert.ok(updateDialog.includes(offer.path))
assert.ok(updateDialog.includes(offer.hash))
assert.match(updateDialog,/<details><summary[^>]*>查看 SHA-256 哈希<\\/summary>/)
for(const text of ['已校验更新包','可信来源','自动重启','短暂断开','配置会保留'])assert.ok(updateDialog.includes(text))
assert.equal(document.activeElement,$('dialogCancel'))
assert.ok(!updateDialog.includes('token'))
const acceptClick=updateDialog.match(/onclick="([^"]+)"[^>]*>确认更新/)[1]
 eval(acceptClick);eval(acceptClick)
 assert.equal(activeDialog,'')
 assert.equal(document.activeElement,pickButton)

receive(offer)
const cancelClick=$('modal').innerHTML.match(/onclick="([^"]+)"[^>]*>取消/)[1]
eval(cancelClick)
assert.equal(activeDialog,'')
receive(offer)
const closeClick=$('modal').innerHTML.match(/onclick="([^"]+)"[^>]*aria-label="关闭"/)[1]
eval(closeClick)
assert.equal(activeDialog,'')
assert.equal(JSON.stringify(sent.slice(updateStart)),JSON.stringify([
 {op:'appUpdatePick',generation:d.generation},
 {op:'appUpdateInstall',generation:d.generation,token:offer.token}
]))

const unsafe='<img src=x onerror="bad()">&'
receive({...offer,current:unsafe,version:unsafe,path:unsafe,hash:unsafe})
assert.ok(!$('modal').innerHTML.includes(unsafe))
assert.equal($('modal').innerHTML.split('&lt;img src=x onerror=&quot;bad()&quot;&gt;&amp;').length-1,4)
eval(cancelClick)
assert.equal(sent.length,updateStart+2)
go('subs')

const startMessages=sent.length
const opener=$('testOpener')
opener.focus()
receive({kind:'removeConfirmation',id:20,name:'<test>',impact:'将停止内核'})
assert.match($('modal').innerHTML,/&lt;test&gt;/)
assert.equal(document.activeElement,$('dialogCancel'))
assert.equal($('app').inert,true)
for(const handler of keyHandlers)handler({key:'Escape',preventDefault(){}})
assert.equal(document.activeElement,opener)
assert.equal($('app').inert,false)
receive({kind:'removeConfirmation',id:21,name:'测试',impact:'将停止内核'})
hide(true)
receive({kind:'removeConfirmation',id:22,name:'测试',impact:'将停止内核'})
receive({kind:'cancelRemoval',id:21})
assert.equal(activeDialog,'confirmation')
receive({kind:'cancelRemoval',id:22})
assert.equal(activeDialog,'')
assert.equal(JSON.stringify(sent.slice(startMessages)),JSON.stringify([
 {op:'removeAnswer',id:20,accepted:false},
 {op:'removeAnswer',id:21,accepted:true},
 {op:'removeAnswer',id:22,accepted:false}
]))

d.vault={snapshots:[{},{}]}
$('vaultKeep').valueAsNumber=1
$('vaultAutomatic').checked=true
$('vaultWebDav').checked=false
 const savedOptions=[],sendVault=vaultSend
vaultSend=(op,args)=>savedOptions.push({op,...args})
vaultSaveOptions();hide()
assert.equal(savedOptions.length,0)
 vaultSaveOptions();hide(true)
  assert.equal(JSON.stringify(savedOptions[0]),JSON.stringify({op:'vaultOptions',keep:1,automatic:true,webDav:false}))
 d.vault.preview={token:'test-restore',empty:true,source:'本机快照',changes:[]}
 assert.match(vaultPreviewHtml(d.vault.preview),/停止内核/)
 vaultConfirmRestore('test-restore');assert.equal(document.activeElement,$('dialogCancel'));hide()
 assert.equal(savedOptions.length,1)
 vaultConfirmRestore('test-restore');hide(true)
  assert.equal(savedOptions.at(-1).op,'vaultRestore')
  vaultSend=sendVault

 go('home')
 const footer=$('foot'),footerHtml=footer.innerHTML
 const footClick=label=>footerHtml.match(new RegExp('onclick="([^"]+)"[^>]*title="'+label+'"'))[1]
 Object.defineProperty(footer,'innerHTML',{get:()=>footerHtml,set(){throw Error('Footer controls were replaced')}})
 const runtime={core:'HiProx-Core-9.8.7+Mihomo-1.19.33',os:'Windows',web:'<test>'}
 receive({...d,dead:false,runtime,port:7890,count:0,down:'4 KB/s',up:'1 KB/s'})
 assert.equal(footer.dataset.running,'true')
 assert.equal($('foot-core-name').textContent,'HiProx Core 9.8.7')
 assert.equal($('foot-status').textContent,'运行中')
 assert.equal($('foot-address').textContent,'127.0.0.1:7890')
 assert.equal($('foot-count').textContent,'0')
 assert.equal($('foot-port').getAttribute('aria-disabled'),'false')
 assert.doesNotMatch(footerHtml,/Mihomo/)
 assert.match(footerHtml,/class="foot-down"[^]*↓[^]*class="foot-up"[^]*↑/)
 assert.equal(coreLabel('1.19.33'),'HiProx Core')
 assert.match(settings(),/HiProx Core 9\\.8\\.7/)

 const portButton=$('foot-port')
 portButton.focus()
 receive({...d,count:12,down:'7 KB/s',up:'2 KB/s'})
 assert.equal(document.activeElement,portButton)
 assert.equal($('foot-count').textContent,'12')
 assert.equal($('foot-down').textContent,'7 KB/s')
 assert.equal($('foot-up').textContent,'2 KB/s')
 eval(footClick('复制本地代理地址'))
 assert.equal(JSON.stringify(sent.at(-1)),JSON.stringify({op:'copyRuntimePort',generation:d.generation,port:7890}))

 const coreButton=$('foot-core')
 coreButton.focus()
 eval(footClick('运行详情'))
 assert.equal(activeDialog,'runtime')
 assert.match($('modal').innerHTML,/<dt>内核<\\/dt><dd>HiProx Core 9\\.8\\.7/)
 assert.match($('modal').innerHTML,/<dt>上游项目<\\/dt><dd>Mihomo · MetaCubeX/)
 assert.match($('modal').innerHTML,/<dt>上游版本<\\/dt><dd>1\\.19\\.33/)
 assert.match($('modal').innerHTML,/&lt;test&gt;/)
 const dialogFocus=document.activeElement
 receive({...d,generation:d.generation+1,dead:true,runtime:undefined})
 assert.equal(activeDialog,'runtime')
 assert.equal(document.activeElement,dialogFocus)
 assert.match($('runtime-rows').innerHTML,/未运行/)
 assert.match($('runtime-rows').innerHTML,/<dt>上游版本<\\/dt><dd>—/)
 for(const handler of keyHandlers)handler({key:'Escape',preventDefault(){}})
 assert.equal(document.activeElement,coreButton)
 assert.equal(footer.dataset.running,'false')
 assert.equal($('foot-port').getAttribute('aria-disabled'),'true')
 for(const id of ['address','count','down','up'])assert.equal($('foot-'+id).textContent,'—')
 const beforeNavigation=sent.length
 eval(footClick('复制本地代理地址'))
 assert.equal(sent.length,beforeNavigation)
 eval(footClick('查看活动连接'))
 assert.equal(page,'connections')
 assert.equal(document.activeElement,$('monitor-title'))
 assert.match($('app').innerHTML,/内核未运行/)
 assert.match($('app').innerHTML,/只显示当前内核跟踪的连接/)
 assert.doesNotMatch($('app').innerHTML,/Mihomo/)
 eval(footClick('查看活动连接'))
 assert.deepEqual(Array.from(sent.slice(beforeNavigation),m=>m.op),['monitorView'])
 assert.equal(sent.at(-1).active,true)
 d.monitor={available:true}
 assert.match(monitorPage(),/等待内核连接快照/)
 d.monitor.error='无法读取内核连接快照'
 assert.match(monitorPage(),/无法读取内核连接快照<\\/small>/)
 d.monitor.asOf='2026-12-17T12:00:00Z'
  d.monitor.error='无法读取内核连接快照，显示上次快照'
  assert.match(monitorPage(),/无法读取内核连接快照，显示上次快照/)

  const qualityView=$('monitor-quality'),statsRetry={dataset:{monitor:'retryStats'}}
  qualityView.querySelector=()=>qualityView.innerHTML?.includes('retryStats')?statsRetry:null
  const statsData={days:1,key:'',catalog:1,points:[]}
  d.monitor.stats=statsData
  $('monitor-stat-line').dataset.catalog='1'
  $('monitor-days').value='7'
  go('stats');assert.match(statsPage(),/流量趋势/);window.setStatsView(true)
  for(const handler of handlers.change)handler({target:{id:'monitor-days',closest:()=>null}})
  const statsStart=sent.length,oldRequest=sent.at(-1).request
  assert.equal(sent.at(-1).op,'monitorStats')
  assert.equal(sent.at(-1).days,7)
  monitorRefresh()
  assert.equal(sent.length,statsStart)
  fireReadTimeout()
  assert.match(qualityView.innerHTML,/读取质量统计超时/)
  d.monitor.stats={...statsData,days:7};monitorRefresh()
  assert.match(qualityView.innerHTML,/读取质量统计超时/)
  const retryStats=()=>handlers.click.forEach(handler=>handler({target:{closest:s=>s==='button[data-monitor]'?statsRetry:null}}))
  retryStats();retryStats()
  assert.equal(sent.length,statsStart+1)
  assert.equal(sent.at(-1).days,7)
  $('monitor-days').value='30'
  for(const handler of handlers.change)handler({target:{id:'monitor-days',closest:()=>null}})
  assert.equal(sent.at(-1).days,30)
  d.monitor.stats={...statsData,days:7};monitorRefresh()
  assert.match(qualityView.innerHTML,/正在读取质量统计/)
  d.monitor.stats={...statsData,days:7,request:oldRequest};monitorRefresh()
  assert.match(qualityView.innerHTML,/正在读取质量统计/)
  statsData.request=sent.at(-1).request
  d.monitor.stats={...statsData,days:30};monitorRefresh()
  assert.match(qualityView.innerHTML,/等待线路样本/)
  assert.doesNotMatch(qualityView.innerHTML,/超时/)

  $('vault').querySelectorAll=()=>[]
  d.vault=null
  go('vault')
  fireReadTimeout()
  assert.match($('vaultSnapshots').innerHTML,/读取快照列表超时/)
  const snapshotStart=sent.length
  retrySnapshots();retrySnapshots()
  assert.deepEqual(Array.from(sent.slice(snapshotStart),m=>m.op),['vaultRefresh'])
  assert.match($('vaultSnapshots').innerHTML,/正在读取快照/)
  d.vault={warning:'无法读取本机保险库设置或快照',snapshots:[]}
  vaultRefresh()
  assert.match($('vaultSnapshots').innerHTML,/重试读取/)
  assert.doesNotMatch($('vaultSnapshots').innerHTML,/暂无快照/)
  retrySnapshots()
  d.vault={keep:10,automatic:false,webDav:false,snapshots:[]}
  vaultRefresh()
  assert.match($('vaultSnapshots').innerHTML,/暂无快照/)
  assert.equal(snapshotTimer,null)
  go('home')
  const previewFixture={token:'vault-preview',source:'本机快照',changes:[]}
  d.vault={keep:10,automatic:false,webDav:false,snapshots:[{id:'S1',kind:'manual',time:'2026-12-17'}]}
  $('vault').querySelectorAll=()=>[]
  $('vaultOptions').dataset.settings='10/false/false'
  go('vault')
  $('vaultKeep').value='17'
  vaultSend('vaultPreviewSnapshot',{snapshot:'S1'})
  const firstRead=sent.at(-1),vaultStart=sent.length
  fireReadTimeout()
  assert.match($('vaultStatus').textContent,/读取本机快照预览超时/)
  d.busy=true;d.vault.running=firstRead.request;vaultRefresh();vaultRetryRead()
  assert.equal($('vaultReadRetry').disabled,true)
  assert.equal(sent.length,vaultStart)
  d.busy=false;delete d.vault.running
  d.vault.result={request:firstRead.request,status:'ok',message:'旧响应'}
  d.vault.preview=previewFixture;vaultRefresh()
  assert.doesNotMatch($('vaultPreview').innerHTML??'',/配置差异预览/)
  vaultRetryRead();vaultRetryRead()
  const nextRead=sent.at(-1)
  assert.equal(sent.length,vaultStart+1)
  assert.equal(nextRead.op,'vaultPreviewSnapshot')
  assert.equal(nextRead.snapshot,'S1')
  assert.notEqual(nextRead.request,firstRead.request)
  d.vault.preview={...previewFixture,token:'fresh'}
  d.vault.result={request:nextRead.request,status:'ok',message:'已生成快照回滚预览'}
  vaultRefresh()
  assert.equal($('vaultReadRetry').hidden,true)
  assert.match($('vaultPreview').innerHTML,/配置差异预览/)
  assert.doesNotMatch($('vaultStatus').textContent,/超时/)
  assert.equal($('vaultKeep').value,'17')
  vaultSend('vaultPreviewSnapshot',{snapshot:'S1'})
  const departedRead=sent.at(-1)
  go('home')
  d.vault.preview={...previewFixture,token:'departed'}
  d.vault.result={request:departedRead.request,status:'ok',message:'离开后的响应'}
  vaultRefresh();go('vault')
  assert.doesNotMatch($('vaultPreview').innerHTML??'',/配置差异预览/)
  assert.equal($('vaultReadRetry').hidden,true)

   // Exercise the bundled view against the speed snapshot and the WebView messages.
   const daily=[{day:'2026-12-15',ms:65,speed:2.4,success:100},{day:'2026-12-17',ms:null,speed:null,success:0}]
   const healthy={id:'T1',name:'节点 <测速>',region:'日本',type:'ss',sourceIndex:0,ready:true,ms:224,age:10,
    rank:87,success:99,jitter:12,history:[210,224],favorite:true,tcpSupported:true,tcp:40,tcpAge:22,
    speed:2.4,speedAge:70,first:101,firstAge:31,downloadFirst:130,downloadBytes:2097152,
    bench:{attempts:3,passed:3,median:75,age:4,lowConfidence:false,lastSpeed:2.4,lastAge:70,failed:false,history:daily}}
   const untested={id:'T2',name:'未测节点',region:'日本',type:'ss',sourceIndex:1,ready:true,ms:220,age:1,
    rank:null,success:null,jitter:null,bench:{attempts:0,passed:0,median:null,lastSpeed:null,history:[]}}
   const slow={...healthy,id:'T3',region:'美国',favorite:false,rank:50,fail:3,speed:null,downloadState:'失败',bench:{...healthy.bench,failed:true}}
   assert.equal(measuredSpeed(slow),null);assert.equal(measuredSpeed({...healthy,speed:null}),null)
   lines=[healthy,untested,slow]
   index=Object.fromEntries(lines.map(x=>[x.id,x]))
   d={...d,lines,dead:false,busy:false,active:'T1',backups:['T3'],speedBusy:false,down:'12 KB/s',up:'2 KB/s',
    sources:[{name:'A'},{name:'B'}],areas:['日本','美国'],speed:{budgetMiB:8,minMiB:1,maxMiB:32,maxSelection:32,
     autoBudgetMiB:50,autoCandidates:false,autoUsedBytes:1048576,latencyColors:[70,160,260,420],
     downloadColors:[0.4,1,2,2.3,10],history:daily.map(row=>({...row,id:'T1'}))}}
   sourcePick=-1;area=-3;search='';quickFilter='全部'
   {
    const failed={...healthy,bench:{...healthy.bench,attempts:3,passed:0,median:null,age:0},speedError:'0/3'}
    assert.equal(measuredSpeed(failed),null)
    assert.ok(quickFilters['异常'](failed)&&!quickFilters['推荐'](failed)&&!quickFilters['高速'](failed))
    const backup={...healthy,speed:null,bench:{delayFailed:true,attempts:4,passed:0,alternateMs:83,referenceSpeed:2.25,lastAge:1}}
    assert.match(nodeReadings(backup),/备用可达/)
    assert.match(nodeReadings(backup),/2.25/)
    assert.equal(measuredSpeed(backup),null)
    assert.ok(!recommended(backup))
    const sampling=nodeReadings({...healthy,speed:null,speedTest:'download'})
    assert.match(sampling,/采样中/);assert.doesNotMatch(sampling,/已过期/)
    const original=lines,oldSort=sort
    lines=Array.from({length:180},(_,i)=>({...untested,id:'N'+i,bench:{attempts:0}}))
    index=Object.fromEntries(lines.map(x=>[x.id,x]))
    d.speedBusy=true;sort='速度'
    assert.equal(orderedLines().length,180)
    lines[179].speed=10
    assert.equal(orderedLines()[0].id,'N0')
    d.speedBusy=false
    assert.equal(orderedLines()[0].id,'N179')
    quickFilter='未测速';d.speedBusy=true
    assert.equal(orderedLines().length,179)
    lines[0].bench.attempts=1
    assert.equal(orderedLines().length,179)
    d.speedBusy=false
    assert.equal(orderedLines().length,178)
    lines=original;index=Object.fromEntries(lines.map(x=>[x.id,x]))
    quickFilter='全部';sort=oldSort;speedPicking=true
    const refresh=refreshSpeedSelection;refreshSpeedSelection=()=>{}
    selectVisible(false);assert.equal(speedSelection.size,3)
    assert.match(lineCard(healthy,false),/speed-picked.*toggleCardSelection/s)
    selectVisible(true);assert.equal(speedSelection.size,0)
    sourcePick=0;selectVisible(false);assert.equal(speedSelection.size,2)
    sourcePick=1;assert.match(speedQueueBar(),/筛选外另选 2 条/);assert.equal(speedSelection.size,2)
    reviewQueue51();assert.match($('modal').innerHTML,/筛选内 0 条，筛选外 2 条/);hide()
    selectVisible(false);assert.equal(speedSelection.size,3)
    toggleSpeedPicking();assert.equal(speedSelection.size,0)
    sourcePick=-1;refreshSpeedSelection=refresh
    healthy.alias='AAA'
    search='aaa';assert.equal(matchingLines()[0],healthy)
    search=healthy.name;assert.ok(matchingLines().includes(healthy))
    search=''
    const priorSort=sort,priorDirection=reverseR
    sort='名称';reverseR=false
    healthy.alias='00001';assert.equal(orderedLines()[0],healthy)
    reverseR=true;assert.equal(orderedLines().at(-1),healthy)
    sort=priorSort;reverseR=priorDirection;delete healthy.alias
    assert.match(subs(),/feedQualityR/)
    editRemark(0);assert.match($('modal').innerHTML,/id="remark" maxlength="40"/);hide()
   }
   assert.equal(latencyLevel(75),4)
   assert.equal(downloadLevel(2.4),5)
   for(const [label,id] of [['综合','T1'],['速度','T1'],['延迟','T1'],['稳定','T3'],['成功率','T3'],['最近','T2'],['默认顺序','T2']]){
    const value=lineSorts[label]
    assert.equal([untested,slow,healthy].sort((a,b)=>value(a)-value(b))[0].id,id)
   }
   for(const [filter,ids] of [['推荐','T1'],['收藏','T1'],['高速','T1'],['低延迟','T1'],['稳定','T1'],['异常','T3'],['未测速','T2']]){
    quickFilter=filter;assert.equal(visibleLines().map(x=>x.id).join(),ids)
   }
   quickFilter='高速';area=0;sourcePick=0;assert.equal(visibleLines().map(x=>x.id).join(),'T1')
   sourcePick=1;assert.equal(visibleLines().length,0);sourcePick=-1;area=-3;quickFilter='全部'
   for(const compact of [false,true]){
    const noReply=nodeReadings({...healthy,ms:0,speed:null,bench:{delayFailed:true,attempts:3,passed:0,age:1}})
    assert.match(noReply,/无响应[^]*下载 未测/)
    assert.match(nodeReadings({...healthy,speed:null,bench:{failed:true}}),/下载 失败/)
    const card=lineCard(healthy,compact)
    assert.match(card,/lag level4[^]*75<[^]*手测 · 4 秒前/)
    assert.match(card,/download level5[^]*2\\.40<[^]*MB\\/s/)
    assert.match(card,/87 分[^]*99%[^]*12 ms/)
    assert.match(card,/主线路/)
    assert.match(card,/aria-pressed="true"/)
    assert.match(lineCard(untested,compact),/评分依据不完整/)
   }
   const savedUi=d.ui
   d.ui={...savedUi,Layout:'route sites mode health'}
   assert.doesNotMatch(home(),/全局实时流量/)
   assert.ok(home().indexOf('线路质量')<home().indexOf('网站连通性'))
   assert.doesNotMatch(home(),/class="dashboard51/)
   assert.ok(home().includes('slideSites(1)'))
   d.ui.Layout+=' traffic'
   assert.match(home(),/全局实时流量[^]*12/)
   assert.doesNotMatch(home(),/class="dashboard51/)
   d.ui=savedUi
   lineExtrasR();assert.match($('modal').innerHTML,/全局实时流量[^]*12 KB\\/s/)
   assert.match(subs(),/近期可用率[^]*实测延迟[^]*最低 75 ms/)
   assert.match(diagnostics(),/主线路分项测速[^]*入口[^]*40 ms[^]*代理[^]*75 ms[^]*下载[^]*首块 130 ms/)
   assert.match(statsPage(),/主动测速历史[^]*2026-12-15[^]*2\\.40 MB\\/s/)
   assert.match(dailyBenchHistory(daily),/2026-12-17[^]*0%/)
   assert.match(benchmarkReadings(healthy),/手测代理延迟[^]*75 ms[^]*首块响应[^]*130 ms/)
   assert.doesNotMatch(benchmarkReadings(healthy),/224 ms/)
   details('T1')
   assert.match($('modal').innerHTML,/后台健康[^]*224 ms[^]*主动测速[^]*完整首次请求[^]*主动测速历史[^]*推荐原因/)
   hide()

   let messageCount=sent.length
   startSpeedQueue('快速',['T1','T2'])
   assert.equal(sent.at(-1).quick,true)
   assert.equal(sent.at(-1).ids.length,2)
   pendingBenchmark=null
   startSpeedQueue('快速',['T1'])
   assert.equal(sent.at(-1).op,'speedQueue');assert.equal(sent.at(-1).quick,true)
   pendingBenchmark=null;startSpeedQueue('基准',['T1'])
   assert.equal(sent.at(-1).baseline,true)
   assert.match(speedEstimate('基准'),/OVHcloud/)
   pendingBenchmark=null;startSpeedQueue('智能',['T1','T3'])
   assert.equal(JSON.stringify(sent.at(-1)),JSON.stringify({op:'speedQueue',generation:d.generation,ids:['T1','T3'],smart:true}))
   pendingBenchmark=null;startSpeedQueue('深度',['T1'])
   assert.equal(JSON.stringify(sent.at(-1)),JSON.stringify({op:'speedQueue',generation:d.generation,ids:['T1']}))
   pendingBenchmark=null;d.speed.queue={running:true,smart:true,active:'T1',total:2,done:1,failed:0,bytes:1572864}
   assert.match(speedQueueBar(),/智能测速队列 1\\/2[^]*1\\.50 MiB[^]*<progress[^]*value="1" max="2"/)
   Object.assign(d.speed.queue,{done:0,delayDone:1,active:null,parallel:2,downloadTotal:0,budget:8388608})
   assert.ok(speedProgressBar().includes('延迟 <b>1/2'))
   assert.match(speedProgress(),/测延迟 · 2 条并发/)
   Object.assign(d.speed.queue,{downloadTotal:2,downloadDone:1,delayDone:2,active:'T1'})
   assert.ok(speedProgressBar().includes('下载 <b>1/2'))
   cancelSpeedQueue();cancelSpeedQueue()
   assert.equal(sent.at(-1).op,'speedCancel')
   assert.equal(sent.slice(messageCount).filter(m=>m.op==='speedCancel').length,1)
   pendingBenchmark=null
   Object.assign(d.speed.queue,{running:false,cancelled:true})
   assert.equal(speedProgressBar(),'')
   assert.equal(speedProgress(),'')
   assert.doesNotMatch(speedQueueBar(),/<progress|取消队列/)
   assert.match(speedQueueBar(),/上次结果/)
   assert.equal(queueOutcome(d.speed.queue),'已取消')
   assert.equal(queueOutcome({done:0,total:3,interrupted:true}),'异常中断')
   assert.equal(queueOutcome({done:2,total:2,insufficient:1}),'部分完成')
   assert.equal(queueOutcome({done:2,total:2,failed:2}),'全部失败')
   assert.equal(queueOutcome({done:2,total:2}),'全部完成')
   delete d.speed.queue

   speedBudgetPanel()
   assert.match($('modal').innerHTML,/下载测速源[^]*Hetzner[^]*自定义/)
   assert.match($('modal').innerHTML,/每日自动下载预算[^]*1\\.00 MiB[^]*允许候选线路自动下载测速/)
   for(const [id,n] of Object.entries({speedBudgetMiB:12,speedAutoBudget:50,latencyColors0:70,latencyColors1:160,
    latencyColors2:260,latencyColors3:420,downloadColors0:0.4,downloadColors1:1,downloadColors2:2,downloadColors3:2.3,downloadColors4:10})){
    Object.assign($(id),{valueAsNumber:n,reportValidity:()=>true})
   }
   $('speedAutoCandidates').checked=true
   messageCount=sent.length
   $('latencyColors1').valueAsNumber=65
   saveSpeedBudget()
   assert.equal(sent.length,messageCount);assert.equal(activeDialog,'speedBudget')
   $('latencyColors1').valueAsNumber=160
   saveSpeedBudget()
   assert.equal(JSON.stringify(sent.at(-1)),JSON.stringify({op:'speedBudget',generation:d.generation,source:'自动',downloadUrl:'',mib:12,
    autoBudgetMiB:50,autoCandidates:true,latencyColors:[70,160,260,420],downloadColors:[0.4,1,2,2.3,10]}))

   let historyReply
   readSpeedHistory(['T1'],history=>historyReply=history)
   assert.equal(sent.at(-1).op,'speedHistory')
   receive({kind:'speedHistory',generation:d.generation-1,history:[]})
   receive({kind:'speedHistory',generation:d.generation,history:[{...daily[0],id:'T2'}]})
   assert.equal(historyReply,undefined)
   receive({kind:'speedHistory',generation:d.generation,history:d.speed.history})
   assert.equal(historyReply,d.speed.history)
   for(const [Mode,label] of [['stable','稳定'],['manual','固定'],['performance','综合'],['speed','速度'],['latency','延迟']]){
    d.strategy={Mode};assert.ok(policyLabel().includes(label))
   }
`,ctx)
vm.runInContext(`
 d.busy=false
 repairConfirm()
 assert.match($('modal').innerHTML,/关闭 TUN 和智能 DNS/)
 hide(false)
 assert.equal(sent.filter(x=>x.op==='repairNetwork').length,0)
 repairConfirm()
 hide(true)
 assert.equal(sent.filter(x=>x.op==='repairNetwork').length,1)
`,ctx)
assert.deepEqual(Array.from(sent.find(x=>x.op==='siteSettings').hosts),['claude.ai'])
assert.equal(sent.filter(x=>x.op==='share').at(-1).action,'copy')
assert.ok(!JSON.stringify(sent).includes('example.invalid'))
assert.equal(sent.find(x=>x.op==='remark').remark,'工作')
console.log('PASS bundled views, source controls, speed filters and sorting, benchmark messages, budget validation, history, strategy modes and existing desktop flows')
