let d,lines=[],index={},page='home',search='',sort='默认顺序',toastTimer,activeDialog='',dirty=false,prevGen=-1,focusEl,priority='',draft
const esc=x=>String(x??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]))
const btn=(label,fn,cls='outline',attr='')=>`<button type="button" class="${cls}" onclick="${fn}" ${attr}>${label}</button>`
let appUpdatePending=false
const localReadTimeout=5000
const send=(op,args={})=>{
 if(op==='appUpdatePick'){
  if(appUpdatePending||d?.downloading||activeDialog==='appUpdate')return
  appUpdatePending=true
  refreshAppUpdateEntry()
 }
 if(d?.busy&&!['quit','appUpdatePick','appUpdateInstall','appUpdateManual'].includes(op)&&!(op==='benchmark'&&args.mode==='cancel'))return toast('正在处理上一项操作，请稍候','warning')
  window.chrome.webview.postMessage({op,generation:d?.generation,...args})
}
const node=id=>index[id],chip=(label,ok=true)=>`<span class="${ok?'ready':'tag'}">${label}</span>`
const regionCode=r=>({'日本':'jp','香港':'hk','美国':'us','新加坡':'sg'})[r]
function countryR(i){if(i===5)return '<svg class="flag" viewBox="0 0 32 22"><rect width="32" height="22" fill="#234681"/><path stroke="white" stroke-width="5" d="M0 0l32 22M0 22 32 0"/><path stroke="#d83246" stroke-width="2" d="M0 0l32 22M0 22 32 0"/><path stroke="white" stroke-width="8" d="M16 0v22M0 11h32"/><path stroke="#d83246" stroke-width="4" d="M16 0v22M0 11h32"/></svg>';return `<svg class="flag" viewBox="0 0 30 21">${['121713 cc3437 f8cd41','','24478d ffffff e74150','c13545 ffffff 29457e','198866 ffffff d73641'][i-4].split(' ').map((c,k)=>`<rect x="${i===6||i===8?k*10:0}" y="${i===6||i===8?0:k*7}" width="${i===6||i===8?10:30}" height="7" fill="#${c}"/>`.replace('height="7"',i===6||i===8?'height="21"':'height="7"')).join('')}</svg>`}
const marker=r=>regionCode(r)?flag(regionCode(r)):["德国","英国","法国","荷兰","意大利"].includes(r)?countryR(4+["德国","英国","法国","荷兰","意大利"].indexOf(r)):`<span class="logo">${ico('globe',19)}</span>`
const short=x=>esc(x?.alias||x?.name?.replace(/[\u{1f1e6}-\u{1f1ff}]/gu,'').trim()||x?.name||'等待检测')
const place=x=>`<div class="place">${marker(x.region)}<div><strong title="${esc(x.name)} · ${esc(sourceLabel(x))} · ${esc(x.type)} · ${esc(nodeRole(x))}">${short(x)}</strong><small class="sub">${esc(x.region)} · ${esc(x.type)}</small></div></div>`
const elapsed=seconds=>Number.isFinite(seconds)&&seconds>=0?(seconds<60?seconds+' 秒前':Math.floor(seconds/60)+' 分钟前'):'未测'
const age=x=>elapsed(x.age)
const usable=x=>x?.ready&&!d.dead
const backups=()=>d.dead?[]:(d.backups||[]).map(node).filter(Boolean)
function toast(t,tone){
 if(!tone){
  // Desktop notices arrive as plain text. Match known messages and leave unknown ones neutral.
  const update=/^订阅更新 (\d+) 份，失败 (\d+) 份$/.exec(t)
  tone='info'
  if(update){
   if(+update[2])tone=+update[1]?'warning':'error'
   else if(+update[1])tone='success'
  }else if(/^(?:操作失败|网络请求失败|连接超时|未找到本地配置|请用保存订阅的 Windows 用户打开|目录不可写|界面错误|连续恢复失败|读取内核状态失败|主线路出口检测失败|网站检测失败|保留线路失败|切换失败|诊断异常|检测异常|判重未完成|无法读取出口历史)(?:[ ·，。]|$)/.test(t)){
   tone='error'
  }else if(/^(?:请等待|上一项操作仍在进行|连接快照暂不可操作|该连接已结束|快捷键请输入|两次输入的备份密码不一致|暂未找到可用线路|内核无响应|TUN 网卡已失效|无法确认 TUN 网卡状态|自动快照已保存，部分旧快照未能清理|.+ 更新失败，保留缓存 · )/.test(t)){
   tone='warning'
  }else if(/^(?:已保存|已关闭单条连接|已清空出口历史|已启用主线路出口检测|已导出当前 Windows 账户专用的加密配置|偏好设置已保存|线路策略已保存|策略已保存|订阅链接已复制|本地代理地址已复制|首选备用已保存|主线路已验证|规则已保存|自定义规则已应用|系统代理已开启|已恢复原系统代理|内核已就绪|TUN 已关闭)/.test(t)){
   tone='success'
  }
 }
 const el=$('toast')
 if(el.append){
  const path={info:'M12 11v5m0-8h.01',success:'m6.5 12 3.5 3.5 7.5-7.5',warning:'M12 7v6m0 4h.01',error:'m8 8 8 8m0-8-8 8'}[tone]
  el.innerHTML=`<div class="toast-card" data-tone="${tone}"><span class="toast-icon" aria-hidden="true"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="${path}"/></svg></span><span>${esc(t)}</span></div>`
 }else el.textContent=t
 clearTimeout(toastTimer)
 toastTimer=setTimeout(()=>{el.textContent=''},4400)
}
document.addEventListener('change',e=>{if(page==='settings'&&e.target.closest('.prefs')){dirty=true;$('savePrefs').disabled=false;$('prefNote').textContent='有未保存的更改'}})
function go(p,focusId){
 if(p===page&&focusId){$(focusId)?.focus();return}
 if(page==='rules'&&ruleDirty){
  if(p===page)return
  confirmPanel('规则尚未保存','<p>当前修改仅保存在草稿中。</p>','放弃修改并离开',ok=>{if(ok){ruleDirty=false;go(p,focusId)}},'继续编辑')
  return
 }
 if(p==='rules'){editingRules=(d.rules||[]).map(x=>({...x}));ruleDirty=false;ruleHost='';ruleId++}
 if(page==='settings'&&dirty){
  if(p===page)return
  confirmPanel('设置尚未保存','<p>离开前可以返回保存，或放弃刚才的修改。</p>','放弃修改并离开',ok=>{if(ok){dirty=false;go(p,focusId)}},'返回设置')
  return
 }
 if(p==='rules')resetRuleTools()
 if(page==='stats'&&p!=='stats')resetStatsRead()
 if(page==='vault'&&p!=='vault')leaveVault()
 if(['connections','stats'].includes(page)!==['connections','stats'].includes(p))window.chrome?.webview?.postMessage({op:'monitorView',active:['connections','stats'].includes(p)})
 hide();page=p;dirty=false;render();scrollTo(0,0)
 if(focusId)$(focusId)?.focus()
}
function service(){
 const r=(area,id)=>!d.on?'未接管流量':!area?'跟随主线路':!usable(node(id))?'等待验证 · '+esc(area):short(node(id))
 return `<section class="panel service"><div class="between"><h2>服务选路</h2>${btn('调整分流'+ico('right',14),'routing()','link')}</div><div class="services">${[['globe','默认线路',d.on?short(node(d.active)):'未开启'],['ai','Google · Gemini',r(d.settings.Google,d.googleLine)],['routes','ChatGPT · Claude',r(d.settings.AI,d.aiLine)]].map(([k,t,v])=>`<div class="serviceitem"><i>${ico(k,21)}</i><div><b>${t}</b><small title="${v}">${d.dead?'等待内核':v}</small></div></div>`).join('')}</div></section>`
}
function graph(x){
 let h=x?.history||[],good=h.filter(v=>v>0)
 if(!good.length)return `<div class="hint">${h.length?'暂无成功响应，后台正在重试':'正在等待首次探测'}</div>`
 let lo=Math.min(...good),hi=Math.max(...good),gap=Math.max(10,hi-lo),X=i=>6+i*468/Math.max(1,h.length-1),Y=v=>65-50*(v-lo)/gap
 let pts=h.map((v,i)=>v?`${!i||!h[i-1]?'M':'L'}${X(i)} ${Y(v)}`:'').join(' ')
 return `<svg class="chart" viewBox="0 0 480 82" preserveAspectRatio="none" aria-label="最近 ${h.length} 次探测，成功 ${good.length} 次"><path d="M0 15H480M0 40H480M0 65H480" stroke="#dbe8e6" stroke-dasharray="4 5"/><path d="${pts}" fill="none" stroke="#009681" stroke-width="2.2" stroke-linejoin="round"/>${h.map((v,i)=>`<circle cx="${X(i)}" cy="${v?Y(v):76}" r="${i===h.length-1||!v?4:2.3}" fill="${v?'#008875':'#d58520'}"><title>${v?v+' ms':'无响应'}</title></circle>`).join('')}</svg><div class="axis"><span>${h.length===1?'首次探测':'较早'}</span><span>${lo} – ${hi} ms${good.length<h.length?' · 橙点为失败':''}</span><span>最近</span></div>`
}
const sourceLabel=x=>d.sources[x.sourceIndex]?.remark||x.source||''
const defaultSpeedColors={latencyColors:[80,150,250,400],downloadColors:[0.3,1,2,5,10]}
const positive=x=>Number.isFinite(x)&&x>0
const manualFailed=x=>x?.bench?.attempts>0&&x.bench.passed===0&&x.bench.age>=0&&x.bench.age<=600
const measuredMs=x=>positive(x?.bench?.median)?x.bench.median:null
const failedDelay=x=>!!x?.bench?.delayFailed||manualFailed(x)
const measuredSpeed=x=>positive(x?.speed)&&!x.bench?.failed&&!failedDelay(x)&&x.speedTest!=='download'?x.speed:null
const speedText=s=>(s<0.001?'＜0.001':s.toFixed(s<0.1?3:2))+' MB/s'
const percentText=n=>Number.isFinite(n)?`${n}%`:'—'
const speedColors=key=>d.speed?.[key]??defaultSpeedColors[key]
function latencyThresholds(){
 const {Fast=150,Good=250,Slow=400}=d.ui||{}
 const bounds=d.speed?.latencyColors
 return bounds?{Fast:bounds[1],Good:bounds[2],Slow:bounds[3]}:{Fast:Fast||150,Good:Good||250,Slow:Slow||400}
}
const deepGreenLimit=fast=>Math.min(80,fast-1)
function standardMs(x){
 return x.ms
}
const downloadValue=x=>x.speedTest==='download'?'采样中':x.downloadState||(positive(measuredSpeed(x))?speedText(measuredSpeed(x)):'未测')
const latencyColors=()=>{
 const {Fast,Good,Slow}=latencyThresholds()
 return d.speed?.latencyColors??[deepGreenLimit(Fast),Fast,Good,Slow]
}
const latencyLevel=ms=>positive(ms)?5-latencyColors().filter(limit=>ms>limit).length:0
const downloadLevel=s=>positive(s)?1+speedColors('downloadColors').filter(limit=>s>=limit).length:0
function metricTicks(level,max){
 return level?`<i class="metric-ticks" aria-hidden="true">${Array.from({length:max},(_,i)=>`<em style="height:${4+i*2}px;opacity:${i<level?1:.23}"></em>`).join('')}</i>`:''
}
function nodeReadings(x,manualOnly=false){
 const manual=measuredMs(x),ms=manual??(!manualOnly?standardMs(x):null)
 const speed=measuredSpeed(x),download=downloadValue(x),bench=x.bench
 const missed=failedDelay(x),alternate=positive(bench?.alternateMs),reference=missed&&positive(bench?.referenceSpeed)
 const lag=x.speedTest==='standard'?'检测中':missed?(alternate?bench.alternateMs+' ms':'无响应'):manual?`${esc(ms)} ms`:!manualOnly&&positive(ms)?`${esc(ms)} ms`:!manualOnly&&x.fail?'无响应':'未测'
 const lagTime=alternate?'备用可达 · 主测 0/'+bench.attempts:missed?`手测 0/${bench.attempts} · ${elapsed(bench.age)}`:manual?`手测 · ${elapsed(bench.age)}${bench.attempts?' · '+bench.passed+'/'+bench.attempts:''}`:
  !manualOnly&&positive(ms)?`后台 · ${age(x)}`:'手测 · 暂无样本'
 const downloadAge=positive(x.speed)?x.speedAge:bench?.lastAge
 const downloadTime=x.speedTest==='download'?'采样中':reference?'仅供参考 · '+elapsed(bench.lastAge):positive(speed)?
  `${bench&&!positive(x.speed)?'上次实测':'最近实测'} · ${elapsed(downloadAge)}${bench?.lowConfidence?' · 仅供参考':bench?.sampleSource?' · '+bench.sampleSource:''}`:positive(bench?.lastSpeed)?`旧值 ${speedText(bench.lastSpeed)} · ${elapsed(bench.lastAge)}`:'暂无有效样本'
 const slot=(kind,label,value,time,level,max)=>{
  const [,number=value,unit]=/^(\S+) (ms|[KM]B\/s)$/.exec(value)||[]
  return `<span class="reading ${kind} level${level}" title="${esc(`${label} ${value} · ${time}`)}"><small>${label}</small><strong>${esc(number)}${unit?`<small>${esc(unit)}</small>`:''}${metricTicks(level,max)}</strong><small class="reading-age">${esc(time)}</small></span>`
 }
 return `<span class="node-readings">${slot('lag','延迟',lag,lagTime,missed?0:latencyLevel(ms),5)}${slot('download','下载',x.speedTest==='download'?'采样中':reference?speedText(bench.referenceSpeed):missed&&!bench?.failed?(positive(bench?.lastSpeed)?'已过期':'未测'):positive(speed)?speedText(speed):bench?.failed?(bench.sampleNote?.includes('限流')?'源限流':x.downloadState||'失败'):positive(bench?.lastSpeed)?'已过期':download,downloadTime,bench?.lowConfidence?0:downloadLevel(speed),6)}</span>`
}
function latency(x,format){
    const ms=standardMs(x)
    const level=d.dead||x.excluded||x.testing||x.fail?0:latencyLevel(ms)
   let tone=''
   if(format&&!d.dead&&!x.excluded){
     if(x.testing)tone=' pending'
     else if(x.fail)tone=x.fail>=failLimit()?' failed':' pending'
   }
    const reading=metric(x),signal=metricTicks(level,5)
    const title=`统一延迟 · ${['暂无有效检测','较慢','一般','良好','快','很快'][level]}`
    return `<strong class="delay rank${level}${tone}" title="${title}">${signal}${format?'延迟 ':''}${esc(reading)}</strong>`
}
function editRemark(i){
 const s=d.sources[i]
 panel('编辑订阅备注',`<p>原名　${esc(s.name)}</p><label for="remark">显示名称</label><input id="remark" maxlength="40" value="${esc(s.remark)}" placeholder="留空恢复原名" onkeydown="if(event.key==='Enter'&&!event.isComposing)saveRemark(${i})"><p>最多 40 个字符，首页和线路页同步显示。</p>${btn('保存备注',`saveRemark(${i})`,'solid block')}`)
 $('remark').select()
}
function saveRemark(index){
 if(d.busy)return toast('正在处理，请稍后保存','warning')
 const remark=$('remark').value.trim()
 if(remark.length>40||/[\x00-\x1f\x7f-\x9f]/.test(remark))return toast('备注最多 40 个字符，不能包含控制字符','warning')
 hide();send('remark',{index,remark})
}
function metric(x){
  const ms=x&&standardMs(x)
  return !x?'等待检测':d.dead?'暂停':x.excluded?(x.duplicate||'已排除'):x.testing?'检测中':x.fail?(x.fail>=failLimit()?'不可用':'复核中'):ms?ms+' ms'+(x.age>90?' · 待复测':''):'待测'
}
function home(){
 let a=node(d.active),bs=backups(),fresh=!d.sources.length
 let status=d.paused?'主线已暂停':fresh?'添加第一份订阅':d.dead?'内核未就绪':!a?'正在寻找线路':a.fail>=failLimit()?'连接异常':a.fail?'正在复查':d.on?'已连接':'未连接'
 let tip=d.paused?'正在复测，恢复前拒绝该组新连接':fresh?'支持从本机 Clash Verge 导入，也可以添加订阅地址。':d.dead?'请检查订阅或查看运行记录':!a?'后台正在检测可用节点':a.fail>=failLimit()?(d.pinned||d.strategy?.Mode==="manual"?"手动固定，请自行选择其他线路":"等待可用的备用线路"):a.fail?`连续 ${a.fail} 次未响应，保持当前线路`:d.on?captureLabel():'开启系统代理后，应用可通过当前线路连接'
 let hero=clayHero(a,fresh,status,tip)
 return composeHome(hero,`<section class="panel stack"><div class="between"><h2>线路质量</h2>${btn((d.global||d.direct?'服务分流暂停':'服务分流')+ico('right'),'routing()','link')}</div>${[a,...bs.slice(0,2)].map((x,i)=>x?btn(`<span class="role">${i?'备用 '+i:'主线路'}</span>${marker(x.region)}<b>${short(x)}${sourceChip(x.sourceIndex)}</b>${nodeReadings(x)}${ico('right')}`,`details('${x.id}')`,'track',`title="${esc(x.name)} · ${esc(sourceLabel(x))}"`):'<p>等待检测结果</p>').join('')}<div class="between rule"><span>${policyLabel()}</span><small>${bs.length?bs.length+' 条备用':'正在寻找备用'}</small></div></section>`+(!d.global&&(d.settings.Google||d.settings.AI)?service():''))
}
let sourcePick=-1
function sourceChip(i){
 const s=d.sources[i]
 if(!s)return ''
 const name=s.remark||s.name
 return `<small class="origin sourcechip src${i%8}" title="${esc(name)} · ${esc(s.name)}">${i+1} · ${esc(name)}</small>`
}
function sourceMenu(){
 return `<select id="sourcePick" aria-label="按订阅筛选" title="只筛选列表，不改变当前连接" class="${sourcePick<0?'':'src'+sourcePick%8}" onchange="chooseSource(+this.value)"><option value="-1">全部订阅（${d.sources.length}）</option>${d.sources.map((s,i)=>`<option value="${i}" ${sourcePick===i?'selected':''}>${i+1} · ${esc(s.remark||s.name)}</option>`).join('')}</select>`
}
const inSource=x=>sourcePick===-1||x.sourceIndex===sourcePick
function chooseSource(i){
 onlySelected51=false;
 sourcePick=i
 if(area>=0&&!lines.some(x=>inSource(x)&&!x.excluded&&x.region===d.areas[area]))area=-3
 render();$('sourcePick')?.focus()
}
function clearSearch(){
 onlySelected51=false
 sourcePick=-1;area=-3;search='';quickFilter='全部';render();$('q')?.focus()
}
let area=-3
let quickFilter='全部'
const recommended=x=>!failedDelay(x)&&!x.speedError&&!x.bench?.failed&&!d.dead&&x.ready&&!x.fail&&!x.excluded&&!x.info&&!x.cooling&&!x.bench?.lowConfidence&&x.rank>=80
const quickFilters={
 '全部':()=>true,
 '可用':x=>x.ready&&!d.dead,
 '推荐':recommended,
 '收藏':x=>x.favorite,
 '高速':x=>!x.bench?.failed&&!x.bench?.lowConfidence&&measuredSpeed(x)>=speedColors('downloadColors')[3],
 '低延迟':x=>!failedDelay(x)&&latencyLevel(measuredMs(x)??standardMs(x))>=4&&!x.fail,
 '稳定':x=>!failedDelay(x)&&x.success>=95&&Number.isFinite(x.jitter)&&x.jitter<=30&&!x.cooling&&!x.fail,
 '异常':x=>!!(failedDelay(x)||x.fail||x.cooling||x.bench?.failed||x.speedError),
 '未测速':x=>!x.bench?.attempts&&!measuredMs(x)&&!positive(measuredSpeed(x))&&!x.first&&!x.tcp
}
const lineSorts={
 '名称':x=>x.name,
 '综合':x=>-(x.rank??-1),
 '速度':x=>!x.bench?.lowConfidence&&positive(measuredSpeed(x))?-measuredSpeed(x):Infinity,
 '延迟':x=>x.fail||manualFailed(x)?Infinity:measuredMs(x)??(standardMs(x)||Infinity),
 '稳定':x=>Number.isFinite(x.jitter)?x.jitter:Infinity,
 '成功率':x=>-(x.success??-1),
 '最近':x=>Math.min(...[x.bench?.age,x.bench?.lastAge,x.firstAge,x.tcpAge,x.age].filter(n=>Number.isFinite(n)&&n>=0)),
 '默认顺序':x=>Number(!!x.info)
}
const nodeChip=(text,kind='')=>`<small class="node-chip${kind?' '+kind:''}">${esc(text)}</small>`
const nodeRole=x=>x.id===d.active?(d.failover?'备用驻留':'主线路'):d.preferred===x.id?'指定备用 1':d.secondary===x.id?'指定备用 2':d.backups?.includes(x.id)?'备用':x.info?'订阅提示':''
function nodeTags(x){
  const role=nodeRole(x)
  const stage=d.speed?.queue?.running&&d.speed.queue.stages?.[x.id]
  return [
    stage&&nodeChip(stage,['失败','中断','部分成功','样本不足'].includes(stage)?'node-attention':'node-role'),
    x.region&&nodeChip(x.region,'node-region'),
    role&&nodeChip(role,role==='订阅提示'?'node-attention':'node-role'),
    x.type&&nodeChip(x.type,'node-protocol'),
    x.favorite&&nodeChip('已收藏'),
    (x.testing||x.fail||x.excluded||d.dead)&&nodeChip(metric(x),'node-attention')
  ].filter(Boolean).join(' ')
}
function quality(x,card=false){
   const h=(x.history||[]).slice(-20)
   const jitter=Number.isFinite(x.jitter)?x.jitter+' ms':'—'
   const success=percentText(x.success)
   const score=Number.isFinite(x.rank)?x.rank+' 分':'未评分'
   const incomplete=![x.rank,x.success,x.jitter].every(Number.isFinite)||!positive(measuredSpeed(x))||x.bench?.lowConfidence||x.bench?.failed
   const title='综合分按成功率 30、下载 25、延迟 20、抖动 15、历史 10 计算。缺少样本不补分。短柱为近期探测，红色表示失败。'
  const warnings=[x.cooling&&nodeChip('恢复中','node-attention'),x.fail&&nodeChip('连败 '+x.fail,'node-attention')].filter(Boolean).join(' ')
  if(card){
    const bars=h.length>=6?'<svg class="mini-quality" aria-hidden="true" preserveAspectRatio="none" viewBox="0 0 60 14">'+h.map((n,i)=>{
      const height=n>0?Math.min(13,Math.max(3,Math.round(n/27))):13
      return `<rect x="${i*56/(h.length-1)}" y="${14-height}" width="3" height="${height}" rx="1" fill="${n<=0?'#c44b47':n>250?'#c18a3d':'currentColor'}"/>`
    }).join('')+'</svg>':''
    const readings=[['评分',score],['成功率',success],['抖动',jitter]].map(([label,value])=>
      `<span><small>${label}</small><strong>${esc(value)}${label==='评分'?bars:''}</strong></span>`).join('')
     return `<span class="node-card-quality" title="${title}">${readings}${incomplete||warnings?`<span class="node-card-warnings">${incomplete?nodeChip('评分依据不完整','node-attention'):''}${warnings}</span>`:''}</span>`
   }
   return `<span class="quality node-chips" title="${title}">${nodeChip('评分 '+score,'node-score')} ${nodeChip('成功率 '+success)} ${nodeChip('抖动 '+jitter)} ${incomplete?nodeChip('评分依据不完整','node-attention'):''} ${warnings}</span>`
}
const listKey=()=>JSON.stringify([d.generation,area,sourcePick,search,quickFilter,sort,reverseR,onlySelected51])
let frozenList
function visibleLines(){
 if(!frozenList||frozenList.key!==listKey())return matchingLines()
 return frozenList.ids.map(node).filter(x=>x&&!!x.excluded===(area===-1))
}
function orderedLines(){
 const key=listKey()
 const hold=d.speedBusy||d.speed?.queue?.running||pendingBenchmark||d.scanning
 if(!hold||frozenList?.key!==key)frozenList=null
 if(frozenList)return visibleLines()
 const value=lineSorts[sort]
 let items=matchingLines().sort((a,b)=>(reverseR?-1:1)*(sort==='名称'?shortName(a).localeCompare(shortName(b),'zh-CN'):value(a)-value(b)))
 if(hold){
  // The first progress update can already contain a measurement.
  if(lineWindow?.key===key)items=lineWindow.items.map(x=>node(x.id)).filter(x=>x&&!!x.excluded===(area===-1))
  frozenList={key,ids:items.map(x=>x.id)}
 }
 if(lineWindow)lineWindow.key=key
 return items
}
function matchingLines(){
 if(onlySelected51)return lines.filter(x=>speedSelection.has(x.id)&&!x.excluded)
 const query=search.trim().toLowerCase()
 return lines.filter(x=>inSource(x)&&(area===-1?x.excluded:!x.excluded&&(area===-3||(area===-2?x.favorite:x.region===d.areas[area])))&&
  (area===-1||quickFilters[quickFilter](x))&&
  (!query||(x.name+(x.alias||'')+x.region+x.type+x.source+sourceLabel(x)).toLowerCase().includes(query)))
}
function chooseQuick(btn){
 onlySelected51=false;
 quickFilter=btn.dataset.filter
 if(area===-1||area===-2){area=-3;render();document.querySelector('.quick-filters [aria-pressed=true]')?.focus();return}
 document.querySelectorAll('.quick-filters button').forEach(el=>el.setAttribute('aria-pressed',String(el===btn)))
 refreshLineSearch()
}
function refreshLineSearch(){

 list()
 if(speedPicking)refreshSpeedSelection()
 const next=document.createElement('div')
 next.innerHTML=lineBar()
 sync(document.querySelector('.linehead'),next.firstElementChild)
}
function scanScope(){
 const ids=visibleLines().filter(x=>!x.excluded).map(x=>x.id)
 if(ids.length)send('rescan',{ids})
}
function lineView51(){return d.settings.LineView||(d.settings.Compact?'dense':'list')}
function choose(target){
 onlySelected51=false;area=target;render();document.querySelector('.area51')?.focus()}
function options(a,selected){return a.map(t=>`<option ${t===selected?'selected':''}>${esc(t)}</option>`).join('')}
function list(tick=false){
 const dest=$('list')
 if(!dest){lineWindow?.observer?.disconnect();lineWindow=null;speedViewportFrame();return}
 const items=orderedLines()
 if($('totalR'))$('totalR').textContent=items.length+' 条'

 const compact=lineView51()!=='cards'
 if($('viewsR')&&$('viewsR').dataset.view!==lineView51()){$('viewsR').innerHTML=viewR();$('viewsR').dataset.view=lineView51()}
 dest.dataset.view=lineView51()
 if(!d.speed){
  const next=document.createElement('div')
  next.id='list';next.className=compact?'dense':''
  next.setAttribute('role','region');next.setAttribute('aria-label','线路列表');next.setAttribute('tabindex','0')
  next.innerHTML=items.map(x=>lineCard(x,compact)).join('')||emptyLineList()
  sync(dest,next)
  if(!tick)dest.scrollTop=0
  return
 }
 if(lineWindow?.dest!==dest){
  lineWindow?.observer?.disconnect()
  const observer=typeof ResizeObserver==='function'?new ResizeObserver(speedViewportFrame):null
  lineWindow={dest,observer,key:listKey()}
  observer?.observe(dest)
  dest.addEventListener('scroll',speedViewportFrame,{passive:true})
 }
 if(!tick||compact!==lineWindow.compact)dest.scrollTop=0
 Object.assign(lineWindow,{items,compact})
 dest.classList.toggle('dense',compact)
 dest.classList.toggle('speed-picking',speedPicking)
 renderLineWindow(true,tick)
 speedViewportFrame()
}
let lineWindow,viewportFrame,viewportStamp='',viewportSent=0
function speedWindowRange(count,columns,row,gap,top,height){
 const pitch=row+gap,rows=Math.ceil(count/columns)
 const first=Math.max(0,Math.min(rows-1,Math.floor(top/pitch))-2)
 const end=Math.min(rows,Math.ceil((top+height)/pitch)+2)
 return {start:first*columns,end:Math.min(count,end*columns),
  before:Math.max(0,first*pitch-gap),after:Math.max(0,(rows-end)*pitch-gap)}
}
function pin51(id){
 const x=node(id),generation=d.generation
 if(!x||x.excluded||d.busy||busySpeed())return
 confirmPanel('固定主线',`<p>固定使用 ${esc(x.name)}，发生故障时也不会自动换线。切换可能中断连接并改变出口 IP。</p>`,'确认固定',ok=>{
  if(ok&&generation===d.generation&&!busySpeed()&&node(id)&&!node(id).excluded)send('pin',{id})
 })
}
function switch51(id){
 const x=node(id)
 if(!x||x.excluded||d.busy||busySpeed())return
 const generation=d.generation
 confirmPanel('切换主线路',`<p>切换到 ${esc(x.name)}。${d.pinned?'将解除原主线固定。':''}继续使用当前策略。${d.strategy?.Mode==='manual'?'当前为手动模式，故障时需要手动换线。':'不会固定新线路。'}已有连接可能中断，出口 IP 可能改变。</p>`,'验证并切换',ok=>{
  if(!ok)return
  if(busySpeed()||generation!==d.generation||!node(id)||node(id).excluded)return toast('线路已更新，请重新选择','warning')
  send('manual',{id})
 })
}
function emptyLineList(){
 if(!d.sources.length)return `<div class="blank"><p>尚未添加线路来源。</p>${btn('添加订阅或节点','addSource()','link')}</div>`
 if(!lines.length&&d.busy)return '<div class="blank" role="status">正在处理线路来源…</div>'
 return `<div class="blank">${(area===-2||quickFilter==='收藏')&&!search?'点击线路右上角的星标即可收藏':'没有符合条件的线路'}${btn('清除筛选','clearSearch()','link')}</div>`
}
function renderLineWindow(refresh=false,keepOrder=false){
 if(!lineWindow)return
 const {dest,items,compact}=lineWindow
 const style=getComputedStyle(dest),row=parseFloat(style.getPropertyValue('--speed-row'))
 const virtual=items.length>60&&row>0
 dest.classList.toggle('speed-virtual',virtual)
 const columns=compact?1:Math.max(1,style.gridTemplateColumns.trim().split(/\s+/).length)
 const {start,end,before,after}=virtual?speedWindowRange(items.length,columns,row,parseFloat(style.rowGap)||0,dest.scrollTop,dest.clientHeight):
  {start:0,end:items.length,before:0,after:0}
 const range=[start,end,before,after].join()
 if(!refresh&&lineWindow.range===range)return
 lineWindow.range=range
 const spacer=(height,key)=>height?`<div data-id="${key}" class="speed-spacer" aria-hidden="true" style="height:${height}px"></div>`:''
 const next=document.createElement('div')
 next.innerHTML=spacer(before,'before')+items.slice(start,end).map(x=>lineCard(x,compact)).join('')+spacer(after,'after')||emptyLineList()
 const previousTop=dest.scrollTop
 const current=new Map([...dest.children].map(el=>[el.dataset.id,el]))
 const focused=dest.contains(document.activeElement)?document.activeElement:null
 let cards=[...next.children]
 if(keepOrder&&(focused||dest.matches(':hover'))&&cards.length===current.size){
  const byId=new Map(cards.map(el=>[el.dataset.id,el]))
  if([...current.keys()].every(id=>byId.has(id)))cards=[...current.keys()].map(id=>byId.get(id))
 }
 const retained=new Set(cards.map(el=>el.dataset.id))
 for(const [id,el] of current)if(!retained.has(id))el.remove()
 for(const [i,card] of cards.entries()){
  const existing=current.get(card.dataset.id)
  if(existing){
   sync(existing,card)
   const selection=existing.querySelector('.speed-select')
   if(selection)selection.checked=speedSelection.has(card.dataset.id)
  }
  const element=existing||card
  if(dest.children[i]!==element)dest.insertBefore(element,dest.children[i]||null)
 }
 if(dest.scrollTop!==previousTop)dest.scrollTop=previousTop
 if(focused&&!activeDialog&&document.activeElement!==focused)
  (focused.isConnected?focused:dest).focus({preventScroll:true})
}
function speedViewportFrame(){
 if(viewportFrame||typeof requestAnimationFrame!=='function')return
 viewportFrame=requestAnimationFrame(()=>{
  viewportFrame=0
  renderLineWindow()
  if(!d?.speed)return
  const ids=[],dest=lineWindow?.dest
  if(dest&&!activeDialog&&!document.hidden&&!d.dead){
   const rect=dest.getBoundingClientRect()
   const top=Math.max(0,rect.top+dest.clientTop),bottom=Math.min(window.innerHeight,rect.top+dest.clientTop+dest.clientHeight)
   for(const card of dest.querySelectorAll('.station')){
    const bounds=card.getBoundingClientRect()
    if(bounds.bottom>top&&bounds.top<bottom&&!node(card.dataset.id)?.excluded)ids.push(card.dataset.id)
    if(ids.length===96)break
   }
  }
  const stamp=d.generation+':'+ids.join(),now=Date.now()
  if(stamp===viewportStamp&&(!ids.length||now-viewportSent<5000))return
  viewportStamp=stamp;viewportSent=now
  window.chrome.webview.postMessage({op:'speedViewport',generation:d.generation,ids})
 })
}
window.addEventListener('scroll',speedViewportFrame,{passive:true})
window.addEventListener('resize',speedViewportFrame)
document.addEventListener('visibilitychange',speedViewportFrame)
let speedPicking=false,speedMode='快速'
const speedSelection=new Set()
const speedModes=['快速','智能','深度','基准']
const busySpeed=()=>!!(d.busy||d.dead||d.speedBusy||d.speed?.queue?.running||pendingBenchmark)
const mibText=n=>Number.isFinite(n)?`${(n/1048576).toFixed(2)} MiB`:'—'
const speedBudgetSummary=()=>`单次上限 ${d.speed.budgetMiB} MiB · 每日自动下载 ${mibText(d.speed.autoUsedBytes)} / ${d.speed.autoBudgetMiB==null?'—':d.speed.autoBudgetMiB+' MiB'} · 候选自动下载 ${d.speed.autoCandidates==null?'—':d.speed.autoCandidates?'开启':'关闭'}`
const baselineSource=()=>d.speed?.source&&d.speed.source!=='自动'?d.speed.source:'OVHcloud'
const speedEstimate=mode=>mode==='快速'?'仅测代理延迟，无下载正文':`${speedSelection.size>d.speed.budgetMiB?'需确认临时上限 '+speedSelection.size:'整组最多 '+d.speed.budgetMiB} MiB 正文，${mode==='智能'?'有响应再测下载，按样本质量复测':mode==='基准'?'固定 '+baselineSource()+'，按深度流程测试':'每条进行延迟、完整首次响应和下载测试'}；协议开销另计`
function speedProgress(){
 const q=d.speed?.queue
 if(q?.running){
  const state=q.cancelling?'正在取消队列':q.smart?'智能测速队列':q.quick?'快速测速队列':'深度测速队列'
  if(Number.isFinite(q.delayDone)){
   const hy=q.hy2?' · 含 Hysteria2 '+q.hy2+'/2':''
   const cap=q.capacity&&q.capacity<q.limit?' · 当前限至 '+q.capacity:''
   const delay=`测延迟 · ${q.parallel} 条并发${q.limit?' / 上限 '+q.limit:''}${hy}${cap}`
   const stage=q.cancelling?state:q.active?q.stages?.[q.active]||'测下载':q.confirmDone<q.confirmTotal?
    `复核延迟 ${q.confirmDone}/${q.confirmTotal} · ${q.parallel} 条并发`:q.delayDone<q.total?delay:'收尾中'
   const used=q.quick?'':` · 正文 ${mibText(q.bytes)} / ${q.budget/1048576} MiB`
   const successes=q.done-q.failed-(q.partial||0)-(q.insufficient||0)
   return `${q.baseline?'基准 · '+esc(q.source)+' · ':q.retrying?'队尾重试 · ':''}${stage}${q.active?' · '+short(node(q.active)):''} · 完整通过 ${successes} · 样本不足 ${q.insufficient||0} · 部分成功 ${q.partial||0} · 失败 ${q.failed}${used}`
  }
  return `${state} ${q.done}/${q.total} · 部分成功 ${q.partial||0} · 失败 ${q.failed} · 已采样 ${mibText(q.bytes)}${q.active?' · '+short(node(q.active)):''}`
 }
 const x=d.speedBusy&&lines.find(x=>x.speedTest)
 if(x)return `${esc(benchmarkStatus(x))} · ${short(x)}${x.speedTest==='download'&&Number.isFinite(x.downloadBytes)?' · 已采样 '+mibText(x.downloadBytes):''}`
 return pendingBenchmark?'正在请求测速…':''
}
function speedProgressBar(){
 const q=d.speed?.queue
 if(q?.running&&q.total&&Number.isFinite(q.delayDone)){
  const bar=(label,n,total)=>`<span>${label} <b>${total?n+'/'+total:'待定'}</b><progress aria-label="${label}" value="${n}" max="${total||1}"></progress></span>`
  const downloads=q.downloadTotal?bar('下载',q.downloadDone,q.downloadTotal):q.delayDone===q.total&&!(q.confirmDone<q.confirmTotal)||!q.running?'<span>无下载任务</span>':bar('下载',0,0)
  return `<div class="speed-phases">${bar('延迟',q.delayDone,q.total)}${q.confirmTotal?bar('复核',q.confirmDone,q.confirmTotal):''}${q.quick?'':downloads}</div>`
 }
 if(q?.running&&q.total>0)return `<progress aria-label="队列完成进度" value="${q.done}" max="${q.total}"></progress>`
 return d.speedBusy||pendingBenchmark?'<progress aria-label="测速进行中"></progress>':''
}
let onlySelected51=false,selectCount51=10
function scopedSpeedIds(){
 return new Set(visibleLines().filter(x=>!x.excluded).map(x=>x.id))
}
function scope51(){return visibleLines().some(x=>!x.excluded)&&!d.busy&&!d.dead}
function speedQueueBar(){
 if(!d.speed)return ''
 const q=d.speed.queue,working=q?.running||d.speedBusy||pendingBenchmark
 const selected=speedSelection.size,scope=speedPicking?scopedSpeedIds():new Set()
 const hidden=selected-[...speedSelection].filter(id=>scope.has(id)).length
 const disabled=busySpeed()?'disabled':''
 const one=d.speedBusy&&lines.find(x=>x.speedTest)
 const choose=btn(speedPicking?'退出':ico('rules',15)+' 多选测速','toggleSpeedPicking()',speedPicking?'link':'solid',disabled)
 const controls=speedPicking?`<b>已选 ${selected}</b>${btn(onlySelected51?'返回筛选':'只看已选','onlySelected51=!onlySelected51;render()','link')}
 <span class="bulkR">${btn('全选','selectVisible(false)','link')+btn('反选','selectVisible(true)','link')+btn('清空','clearSpeedSelection()','link')}</span>
 <input aria-label="选择数量" id="pickCount51" type="number" min="1" max="${scope.size}" value="${selectCount51}" oninput="selectCount51=this.valueAsNumber" title="输入数量后按回车，或点选前 N 条" onkeydown="if(event.key==='Enter')selectVisible(false,selectCount51)">
 ${btn('选前 N 条','selectVisible(false,selectCount51)','link','title="按当前排序重选当前筛选范围，不清除范围外的勾选"')}

 ${btn('测速 · '+selected,'reviewQueue51()','solid',selected&&!disabled?'':'disabled')}`:''
 return `<div id="speedQueueBar" class="speed-toolbar"><div class="row">
 ${working?`<small role="status">${speedProgress()}</small>${q?.running?btn('取消队列','cancelSpeedQueue()','outline',q.cancelling?'disabled':''):one?btn('取消测速','cancelActiveBenchmark()','outline',pendingBenchmark?'disabled':''):''}`:speedPicking?controls+choose+(q?.total?btn('上次结果','lastQueue51()','link'):''):btn(ico('routes',15)+' 测延迟',"planR(orderedLines().filter(x=>!x.excluded).map(x=>x.id))",'outline',d.scanning||!scope51()?'disabled':'')+choose+(q?.total?btn('上次结果','lastQueue51()','link'):'')}
 </div>${working?speedProgressBar():speedPicking?`<small>筛选内 ${scope.size} 条 · 已选 ${selected-hidden} 条${hidden?' · 筛选外另选 '+hidden+' 条，也会测速':''}</small>`:''}</div>`
}
function queueOutcome(q){
 if(q.cancelled)return '已取消'
 if(q.interrupted||q.done<q.total)return '异常中断'
 if(q.failed===q.total)return '全部失败'
 return q.failed||q.partial||q.insufficient?'部分完成':'全部完成'
}
function lastQueue51(){
 const q=d.speed.queue
 if(!q?.total||q.running)return
 panel('上次测速结果','<p id="queueLoading">正在读取本批结果…</p>','queueResults')
 if(d.lineSession)window.chrome.webview.postMessage({op:'speedResults',generation:d.generation})
 else showQueueResults(q,{})
 setTimeout(()=>{if(activeDialog==='queueResults'&&$('queueLoading'))$('queueLoading').innerHTML='暂时无法读取。'+btn('重试','lastQueue51()','link')},5000)
}
const queueMode=q=>q.quick?'快速':q.smart?'智能':q.baseline?'基准':'深度'
function retryQueue51(resume){
 const q=d.speed.queue
 const ids=Object.entries(q.stages).filter(([id,v])=>node(id)&&!node(id).excluded&&(resume?['中断','已取消'].includes(v):['失败','部分成功','样本不足'].includes(v))).map(([id])=>id)
 if(!ids.length)return toast('没有可重测的线路','warning')
 planR(ids,queueMode(q),q.per||2)
}
function showQueueResults(q,rows){
 if(activeDialog!=='queueResults'||!q||q.running)return
 const values=Object.entries(q.stages||{})
 const time=q.ended?new Date(q.ended).toLocaleString():''
 const seconds=q.started&&q.ended?Math.max(0,Math.round((Date.parse(q.ended)-Date.parse(q.started))/1000)):0
 const low=Object.values(rows).filter(r=>r.low).length
 const partial=(q.partial||0)+(q.insufficient||0)
 const success=q.done-(q.failed||0)-partial
 const actions=(q.done<q.total?btn('继续未完成','retryQueue51(true)','outline'):'')+(q.failed||q.partial||q.insufficient?btn('重测异常线路','retryQueue51(false)','solid'):'')+btn('关闭','hide()','outline')
 const list=values.map(([id,v])=>{
  const r=rows[id],x=node(id)
  if(!x)return ''
  const facts=[r?.at?new Date(r.at).toLocaleTimeString():'',r?.ms!=null?r.ms+' ms':'',r?.speed!=null?speedText(r.speed)+(r.low?'（仅供参考）':''):'',r?.source,r?.error].filter(Boolean)
  return btn('<b>'+short(x)+' · '+esc(v==='样本不足'?'部分成功 · 样本不足':v)+'</b>'+(facts.length?'<small>'+esc(facts.join(' · '))+'</small>':''),`details('${id}')`,'outline')
 }).join('')
 panel('上次测速结果',`<p class="queue-summary"><b>${queueOutcome(q)} · ${queueMode(q)}测速</b>　${esc(time)} · ${seconds} 秒<br>共 ${q.total} 条 · 成功 ${success} · 部分成功 ${partial} · 失败 ${q.failed||0} · 未完成 ${q.total-q.done}${q.quick?'':'<br>下载质量（单独统计） · 有效 '+(q.successfulDownloads||0)+' · 样本不足 '+low+' · 正文 '+mibText(q.bytes)}</p><small>本批快照 · 点击线路查看最新数据，可能与本次不同。</small><div class="queue-results">${list}</div>`,'queueResults',actions)
}
function refreshSpeedSelection(){
 if(onlySelected51&&!busySpeed()){if(!speedSelection.size){onlySelected51=false;return render()}list(true)}
 const toolbar=$('speedQueueBar')
 if(toolbar){
  const next=document.createElement('div')
  next.innerHTML=speedQueueBar()
  sync(toolbar,next.firstElementChild)
 }
 if(lineWindow){
  lineWindow.dest.classList.toggle('speed-picking',speedPicking)
  renderLineWindow(true,true)
 }
}
function toggleSpeedPicking(){
 speedPicking=!speedPicking
 if(!speedPicking){speedSelection.clear();if(onlySelected51){onlySelected51=false;return render()}}
 refreshSpeedSelection()
}
function clearSpeedSelection(){speedSelection.clear();if(onlySelected51){onlySelected51=false;render()}else refreshSpeedSelection()}
function toggleCardSelection(button){
 const input=button.closest('.station').querySelector('.speed-select')
 if(input){input.checked=!input.checked;pickSpeed(input)}
}
function selectVisible(invert,n){
 if(busySpeed())return
 const rows=orderedLines().filter(x=>!x.excluded)
 if(n!==undefined&&(!Number.isInteger(n)||n<1||n>rows.length))return toast('请输入 1 到 '+rows.length+' 的整数','warning')
 const next=new Set(speedSelection)
 rows.forEach((x,i)=>{
  if(invert?speedSelection.has(x.id):i>=n)next.delete(x.id)
  else next.add(x.id)
 })
 if(next.size>d.speed.maxSelection)return toast(`共选 ${next.size} 条，最多 ${d.speed.maxSelection} 条。请清空后重新选择。`,'warning')
 speedSelection.clear()
 for(const id of next)speedSelection.add(id)
 refreshSpeedSelection()
}
function pickSpeed(input){
 if(busySpeed()){input.checked=!input.checked;return}
 const id=input.closest('.station').dataset.id
 if(!input.checked)speedSelection.delete(id)
 else if(speedSelection.size<d.speed.maxSelection)speedSelection.add(id)
 else{
  input.checked=false
  toast('最多选择 '+d.speed.maxSelection+' 条线路','warning')
  return
 }
 refreshSpeedSelection()
}
function startSpeedQueue(mode=speedMode,ids,onceMiB=0,per=0){
 if(!ids)ids=[...speedSelection]
 if(!d.speed||busySpeed()||!speedModes.includes(mode)||!ids.length||ids.length>d.speed.maxSelection||
   ids.some(id=>!node(id)||node(id).excluded))return
 if(mode!=='快速'&&ids.length>d.speed.budgetMiB&&!onceMiB){
  const generation=d.generation
  confirmPanel('本次测速预算不足',`<p>已选 ${ids.length} 条，当前上限 ${d.speed.budgetMiB} MiB。每条下载至少需要 1 MiB 的预算。仅本次提高上限，原设置不变。握手和协议开销另计。</p>`,`本次最多 ${ids.length} MiB`,ok=>{
   if(!ok)return
   if(generation!==d.generation||ids.some(id=>!speedSelection.has(id)))return toast('所选线路已更新，请重新选择','warning')
   startSpeedQueue(mode,ids,ids.length)
  })
  return
 }
 const [id]=ids
 const request=mode==='智能'?{ids,smart:true}:mode==='快速'?{ids,quick:true}:mode==='基准'?{ids,baseline:true}:{ids}
 if(onceMiB)request.onceMiB=onceMiB
 if(per&&mode!=='快速')request.perMiB=per
 send('speedQueue',request)
 waitBenchmark51({id,mode})
 if(activeDialog==='nodeDetail')updateBenchmark(node(detailId))
 if(page==='lines')refreshSpeedSelection()
}
function cancelSpeedQueue(){
 if(!d.speed?.queue?.running||d.speed.queue.cancelling||pendingBenchmark?.mode==='cancel')return
 window.chrome.webview.postMessage({op:'speedCancel',generation:d.generation})
 waitBenchmark51({id:d.speed.queue.active,mode:'cancel'})
 if(page==='lines')refreshSpeedSelection()
}
function cancelActiveBenchmark(){
 const x=lines.find(x=>x.speedTest)
 if(!benchmarkAllowed(x,'cancel')||d.speed?.queue?.running)return
 send('benchmark',{id:x.id,mode:'cancel'})
 waitBenchmark51({id:x.id,mode:'cancel'})
 refreshSpeedSelection()
}
function speedBudgetPanel(){
 if(!d.speed)return
 const {budgetMiB,minMiB,maxMiB,autoBudgetMiB,autoCandidates,autoUsedBytes}=d.speed
 panel('测速设置',`<label for="downloadSource">下载测速源</label>
   <select id="downloadSource" onchange="$('downloadUrlBox').hidden=this.value!=='自定义'">${options(['自动','Cloudflare','OVHcloud','OVHcloud 新加坡','Hetzner','自定义'],d.speed.source||'自动')}</select>
   <div id="downloadUrlBox" ${d.speed.source==='自定义'?'':'hidden'}><label for="downloadUrl">HTTPS 文件地址（支持 Range）</label>
   <input id="downloadUrl" type="url" placeholder="https://example.com/test.bin" value="${esc(d.speed.downloadUrl||'')}"></div>
   <p>自动模式按出口避开限流的测速源。指定来源后只测该源，适合横向比较。每条分到至少 2 MiB 时可同源复测。</p>
   <label for="speedBudgetMiB">单次或整队下载正文上限（MiB）</label>
   <input id="speedBudgetMiB" type="number" min="${minMiB}" max="${maxMiB}" step="1" value="${budgetMiB}" required>
   <label for="speedAutoBudget">每日自动下载预算（MiB）</label>
   <input id="speedAutoBudget" list="speedDailyPresets" type="number" min="1" max="102400" step="1" value="${esc(autoBudgetMiB)}" required>
   <datalist id="speedDailyPresets"><option value="50"></option><option value="100"></option><option value="300"></option></datalist>
   <p>自动测速已用 ${mibText(autoUsedBytes)}，剩余 ${mibText(Math.max(0,autoBudgetMiB*1048576-autoUsedBytes))}。当地时间 ${new Date(new Date().setUTCHours(24,0,0,0)).toTimeString().slice(0,5)} 重置。手动队列共享单次预算，协议开销另计。</p>
   ${check('speedAutoCandidates','允许候选线路自动下载测速',autoCandidates)}
   ${Object.entries(defaultSpeedColors).map(([key,defaults])=>`<fieldset class="speed-color-fields">
    <legend>${key==='latencyColors'?'延迟颜色上限（ms）':'下载颜色下限（MB/s）'}</legend>
    ${speedColors(key).map((v,i)=>`<label><span class="${key==='latencyColors'?'lag level'+(5-i):'download level'+(i+2)}">${key==='latencyColors'?'≤':'≥'} 第 ${i+1} 档</span><input id="${key}${i}" type="number" ${key==='latencyColors'?'min="1" max="60000" step="1"':'step="any"'} value="${esc(v)}" placeholder="${defaults[i]}" required></label>`).join('')}
   </fieldset>`).join('')}
   <p>阈值需严格递增。延迟越低档位越好，下载越快档位越高。</p>
   ${btn('保存测速设置','saveSpeedBudget()','solid block')}`,'speedBudget')
 $('speedBudgetMiB').focus()
}
function saveSpeedBudget(){
 if(activeDialog!=='speedBudget')return
 if(d.busy)return toast('请等待当前操作完成','warning')
 const mib=$('speedBudgetMiB'),auto=$('speedAutoBudget')
 if(!mib.reportValidity()||!auto.reportValidity())return
 const colors={}
 for(const [key,defaults] of Object.entries(defaultSpeedColors)){
  const fields=defaults.map((_,i)=>$(key+i))
  if(fields.some(input=>!input.reportValidity()))return
  colors[key]=fields.map(input=>input.valueAsNumber)
  const invalid=colors[key].findIndex((value,i)=>!positive(value)||(i>0&&value<=colors[key][i-1]))
  if(invalid!==-1){fields[invalid].focus();return toast('颜色阈值需为严格递增的正数','warning')}
 }
 const source=$('downloadSource').value||'自动',downloadUrl=($('downloadUrl').value||'').trim()
 if(source==='自定义'){
  try{
   const url=new URL(downloadUrl)
   if(url.protocol!=='https:'||url.username||url.password||url.hash||url.hostname==='localhost'||downloadUrl.length>2048)throw Error()
  }catch{ $('downloadUrl').focus();return toast('请填写不含登录信息和片段的 HTTPS 文件地址','warning') }
 }
 const args={source,downloadUrl:source==='自定义'?downloadUrl:d.speed.downloadUrl||'',mib:mib.valueAsNumber,autoBudgetMiB:auto.valueAsNumber,autoCandidates:$('speedAutoCandidates').checked,...colors}
 hide()
 send('speedBudget',args)
}
let dialogAnswer,removalPrompt
function panel(title,content,type='dialog',actions=''){
 if(activeDialog)hide(false,false)
 else focusEl=document.activeElement
  activeDialog=type
  speedViewportFrame()
  $('modal').innerHTML=`<div class="shade" onclick="if(event.target===this)hide()"><aside class="${['nodeDetail','strategy','lineReport','strategyDialog','logs'].includes(type)||['线路策略','节点详情','线路稳定性'].includes(title)?'drawerR':''}" role="dialog" aria-modal="true" aria-labelledby="dialogTitle" data-dialog="${type}"><div class="between dialog-heading"><h2 id="dialogTitle">${esc(title)}</h2>${btn(ico('close',20),'hide()','smallbtn','aria-label="关闭"')}</div>${actions?`<div class="dialog-body">${content}</div><div class="dialog-actions dialog-footer">${actions}</div>`:content}</aside></div>`
 for(const id of ['hdr','app','foot'])$(id).inert=true
 document.body.style.overflow='hidden'
 const initial=document.querySelector('#modal aside > button[onclick="hide()"]')||
  document.querySelector('#modal .dialog-heading button')
 initial.focus()
}
function confirmPanel(title,content,label,answer,cancel='取消'){
  panel(title,content,'confirmation',btn(esc(cancel),'hide()','outline','id="dialogCancel"')+btn(esc(label),'hide(true)','solid dialog-danger'))
 dialogAnswer=answer
 $('dialogCancel').focus()
}
function legacyPrompt(){
 confirmPanel('导入旧版配置','<p>选择旧版 HiProx 的 data 文件夹。将替换当前偏好和规则，导入订阅、收藏和线路策略。旧版文件保留，历史记录和备份不迁移。</p>','选择文件夹',ok=>{if(ok)send('legacyImport')})
}
function uninstallPrompt(){
 panel('卸载 HiProx',`<p>卸载将关闭 HiProx 并恢复原系统代理。默认保留本机配置，重新安装后可继续使用。</p>
  <label><input type="checkbox" id="purgeData">同时永久清除安装版的配置、订阅、缓存和本地备份</label>`,'uninstall',
  btn('取消','hide()','outline','id="dialogCancel"')+btn('卸载','removeInstalled()','solid dialog-danger'))
 $('dialogCancel').focus()
}
function removeInstalled(){
 const purge=$('purgeData').checked
 hide()
 if(purge)confirmPanel('永久清除数据？','<p>此操作无法撤销。旧版绿色版文件不受影响。</p>','清除并卸载',ok=>{if(ok)send('removeApp',{purge:true})})
 else send('removeApp',{purge:false})
}
function supportUrl(state){
 const url=state?.supportUrl
 return typeof url==='string'&&/^https:\/\/afdian\.com\/a\/[A-Za-z0-9_-]+$/.test(url)?url:''
}
function showSupport(){
 const url=supportUrl(d)
 if(!url)return
 panel('支持作者',`<div class="support-fuel"><div class="support-art" aria-hidden="true"></div><div><strong>给作者加个蛋？</strong><p>线路有备用，作者只有一个。<br>偶尔也得补充一下蛋白质。</p></div></div>
 <div class="support-tiers"><span>加个蛋 · ¥5</span><span>请杯咖啡 · ¥15</span><span>加份夜宵 · ¥30</span></div>
 <p>赞助一次，开心一次。在爱发电选 1 个月即可，不自动续费。</p>
 <p class="support-note">自愿赞助用于 HiProx 的开发与维护。赞不赞助，功能都一样。这里不提供线路或订阅。</p>
 <div class="support-homepage"><small>爱发电主页链接</small><bdi dir="ltr">${esc(url)}</bdi></div>
  <p id="supportBrowser">点击「打开爱发电主页」会使用外部浏览器。</p>`,'support',
  btn('下次一定','hide()','outline')+btn('复制链接',"send('supportCopy')",'outline')+btn('打开爱发电主页',"send('supportOpen')",'solid','aria-describedby="supportBrowser"'))
}
function releaseText(notes){
 if(!notes)return '暂时无法读取更新说明，请打开 GitHub 发布页。'
 const parts=notes.split(/^## +(?:简体中文|English)\s*$/mi)
 const text=parts.length===3?parts[document.documentElement?.lang==='en'?2:1]:notes
 return text.replace(/^#{1,4} +/gm,'').replace(/\*\*/g,'').replace(/^[-*] /gm,'• ').trim()
}
function openUpdateNotes(){
 if(!d.updateVersion)return
 panel('HiProx '+d.updateVersion,`<h3>更新说明</h3><p id="releaseStatus" role="status">${esc(d.updateStatus)}</p><div class="release-notes" id="releaseNotes">${esc(releaseText(d.releaseNotes))}</div>`,'releaseNotes',
  btn('稍后','hide()','outline')+btn('GitHub',"send('appUpdateManual')",'outline')+
  (d.legacyBuild?'':btn(d.updateReady?'安装并重启':'下载更新',"hide();send('appUpdatePick')",'solid','id="releaseAction"'+(d.downloading?' disabled':''))))
}
function showAppUpdate({version,current,path,hash,token,notes}){
 if(typeof token!=='string'||!token)return
 panel('确认软件更新',`<p class="app-update-version">当前版本：<b>${esc(current)}</b> → 新版本：<b>${esc(version)}</b></p>
 ${notes?`<details><summary>更新说明</summary><div class="release-notes">${esc(releaseText(notes))}</div></details>`:''}
 <div class="app-update-file"><p>更新来源：<bdi dir="ltr">${esc(path)}</bdi></p>
 <details><summary tabindex="0">查看 SHA-256 哈希</summary><code dir="ltr">${esc(hash)}</code></details></div>
 <p>已校验更新包，请确认来自可信来源。</p>
  <p>更新将自动重启 HiProx，网络可能短暂断开，现有配置会保留。</p>`,'appUpdate',
  btn('取消','hide()','outline','id="dialogCancel"')+btn('确认更新','hide(true)','solid'))
 dialogAnswer=accepted=>{if(accepted)send('appUpdateInstall',{token})}
 $('dialogCancel').focus()
}
function hide(accepted=false,restore=true){
 if(!activeDialog)return
 if(activeDialog==='rulePreview'&&$('matchDockR')&&$('previewR'))$('matchDockR').append($('previewR'))
 if(activeDialog==='intake'||activeDialog==='exportNode')resetIntake()
 if(activeDialog==='share'){forgetSecret();shareIndex=-1}
 if(activeDialog==='lineReport'){
  clearTimeout(lineReport.timer)
  lineReport=null
 }
 const answer=dialogAnswer
 dialogAnswer=undefined
 removalPrompt=undefined
  activeDialog=''
  if(page==='lines'&&lineWindow){list(true);refreshSpeedSelection()}
  speedViewportFrame()
 $('modal').innerHTML=''
 document.body.style.overflow=''
 for(const id of ['hdr','app','foot'])$(id).inert=false
 if(restore){
  const target=focusEl?.isConnected?focusEl:appUpdateFocus(focusEl)
  if(target)target.focus()
  else document.querySelector('#hdr nav [aria-current="page"]')?.focus()
  focusEl=undefined
 }
 answer?.(accepted)
}
document.addEventListener('keydown',e=>{
 if(!activeDialog)return
  if(e.key==='Escape'){
   e.preventDefault()
   if(activeDialog==='filters'&&!$('clearExPrompt').hidden)reviewClearEx(false)
   else hide()
   return
  }
 if(e.key==='Tab'){
   const controls=[...document.querySelectorAll('#modal aside :is(button,input,textarea,select,summary,a[href],[tabindex]):not(:disabled)')]
  const focusable=controls.filter(el=>el.tabIndex>=0&&el.getClientRects().length)
  const first=focusable[0],last=focusable.at(-1)
  if(e.shiftKey&&document.activeElement===first){e.preventDefault();last.focus()}
  else if(!e.shiftKey&&document.activeElement===last){e.preventDefault();first.focus()}
 }
})
let detailId,pendingBenchmark
function waitBenchmark51(request){
 pendingBenchmark=request
 setTimeout(()=>{
  if(pendingBenchmark!==request)return
  pendingBenchmark=undefined
  if(page==='lines')refreshSpeedSelection()
  if(activeDialog==='nodeDetail'&&node(detailId))updateBenchmark(node(detailId))
  toast('未收到测速状态，请确认队列状态后重试','warning')
 },10000)
}
const benchmarkModes={tcp:'TCP 入口',standard:'标准延迟',first:'完整首次响应',download:'下载测速'}
function benchmarkAllowed(x,mode){
 if(!x||typeof d.speedBusy!=='boolean'||pendingBenchmark)return false
 if(mode==='cancel')return !d.speed?.queue?.cancelling&&(!!x.speedTest||!!d.speed?.queue?.running)
 return Object.hasOwn(benchmarkModes,mode)&&!d.speedBusy&&!x.speedTest&&!d.dead&&!d.busy&&!x.excluded&&
  (mode!=='tcp'||x.tcpSupported===true)
}
function benchmarkStatus(x){
 if(!x)return '线路已更新，请重新打开节点详情。'
 if(pendingBenchmark?.mode==='cancel'&&pendingBenchmark.id===x.id)return '正在请求取消…'
 if(x.speedTest)return `正在测速：${Object.hasOwn(benchmarkModes,x.speedTest)?benchmarkModes[x.speedTest]:'检测中'}`
 if(d.speed?.queue?.active===x.id)return '正在执行测速队列。'
 if(pendingBenchmark?.id===x.id)return '正在请求测速…'
 if(d.speedBusy||pendingBenchmark)return '另一条线路正在测速。'
 if(typeof d.speedBusy!=='boolean')return '当前版本的宿主未提供单项测速。'
 if(d.dead||x.excluded)return '当前线路不可发起测速。'
 return ''
}
function benchmarkReadings(x){
 const reading=(label,value,seconds)=>{
  const stamp=Number.isFinite(seconds)&&seconds>=0&&value!=='未测'&&value!=='不适用'?`<small>上次 ${elapsed(seconds)}</small>`:''
  return `<div><dt>${label}</dt><dd><strong>${esc(value)}</strong>${stamp}</dd></div>`
 }
 const msValue=ms=>ms>0?ms+' ms':'未测'
  const bench=x?.bench,attempts=bench?.attempts
  return reading('TCP 入口',x?.tcpSupported===false?'不适用':msValue(x?.tcp),x?.tcpAge)+
   reading('手测代理延迟（中位数）',msValue(measuredMs(x)),bench?.age)+
   (Number.isFinite(attempts)?reading('代理延迟样本',`${bench.passed??'—'} / ${attempts} 成功`):'')+
   (positive(bench?.alternateMs)?reading('备用地址延迟',msValue(bench.alternateMs),bench.age):'')+
   (positive(bench?.referenceSpeed)?reading('主测无响应，下载仅供参考',speedText(bench.referenceSpeed),bench.lastAge):'')+
   reading('完整首次请求耗时',msValue(x?.first),x?.firstAge)+
   reading('到测速源的下载速度',positive(measuredSpeed(x))?speedText(measuredSpeed(x)):x?downloadValue(x):'未测',x?.speedAge??bench?.lastAge)+
   (bench?.sampleSource?reading('本次测速源',bench.sampleSource)+reading('限流范围',!bench.exitChecked?'未触发出口查询':bench.exitKnown?'当前出口与测速源':'当前线路与测速源'):'')+
   (bench?.trend?reading('同源趋势',bench.trend):'')+
   (bench?.sampleNote?reading('复测与对照',bench.sampleNote):'')+
   (bench?.failed||bench?.lowConfidence?reading('下载样本状态',bench.failed?(bench.sampleNote?.includes('限流')?'测速源限流，下载未确认':'本次未确认下载速度'):'仅供参考，不参与选线'):'')+
   (x?.downloadBytes?reading('首块响应',msValue(x.downloadFirst))+reading('已接收',Math.round(x.downloadBytes/1024)+' KiB')+
    reading('正文用时',Number.isFinite(x.bodyMs)?(x.bodyMs/1000).toFixed(2)+' s':'未测')+
    reading('最长读取间隔',Number.isFinite(x.gap)?x.gap+' ms':'未测'):'')
}
function benchmarkPanel(x){
 const control=(mode,label,cls='outline')=>btn(label,`runBenchmark('${mode}')`,cls,
  `id="benchmark-${mode}" aria-disabled="${!benchmarkAllowed(x,mode)}"${mode==='download'?' aria-describedby="benchmark-traffic"':''}`)
 const queueControl=mode=>btn(mode+'测速',`startSpeedQueue('${mode}',[detailId])`,'outline',`id="benchmark-${mode}" aria-disabled="${busySpeed()||!!x.excluded}"`)
 return `<section class="node-benchmark" aria-labelledby="benchmark-title"><h3 id="benchmark-title">主动测速</h3>
   <dl id="benchmark-readings">${benchmarkReadings(x)}</dl>
   <div class="benchmark-actions">${d.speed?speedModes.map(queueControl).join(''):control('standard','快速测速')}${control('cancel',d.speed?.queue?.running?'取消队列':'取消测速')}</div>
    <small id="benchmark-traffic">${benchmarkTraffic()}</small>
    <details><summary>单项测速</summary><div class="benchmark-actions">${control('tcp','测 TCP 入口')}${control('first','测完整首次响应')}${control('download','单测下载')}</div></details>
   <p id="benchmark-status" role="status">${benchmarkStatus(x)}</p>
   <div id="benchmark-progress">${benchmarkProgress(x)}</div>
   <p id="benchmark-error" role="alert">${esc(x.speedError)}</p></section>`
}
function benchmarkTraffic(){
 return `快速仅测延迟。智能按需复测下载。深度增加首次响应并尽量复测。基准固定使用 ${baselineSource()}，按深度流程测试。下载速度仅代表到该测速源的表现，目标网站请看站点检测。单次或整队最多 ${d.speed?.budgetMiB??8} MiB 正文，协议开销另计。`
}
function benchmarkProgress(x){
 if(!x||(!x.speedTest&&d.speed?.queue?.active!==x.id&&pendingBenchmark?.id!==x.id))return ''
 return `${speedProgressBar()}${d.speed?.queue?.running?`<small role="status">${speedProgress()}</small>`:''}`
}
function updateBenchmark(x){
 const readings=$('benchmark-readings'),html=benchmarkReadings(x)
 if(readings.innerHTML!==html)readings.innerHTML=html
 for(const mode of [...Object.keys(benchmarkModes),'cancel']){
  const button=$('benchmark-'+mode),disabled=String(!benchmarkAllowed(x,mode))
  if(button&&button.getAttribute('aria-disabled')!==disabled)button.setAttribute('aria-disabled',disabled)
 }
 for(const mode of speedModes)$('benchmark-'+mode)?.setAttribute('aria-disabled',String(busySpeed()||!x||!!x.excluded))
 const progress=$('benchmark-progress'),htmlProgress=benchmarkProgress(x)
 if(progress.innerHTML!==htmlProgress)progress.innerHTML=htmlProgress
 const status=$('benchmark-status'),error=$('benchmark-error'),text=benchmarkStatus(x)
 const traffic=$('benchmark-traffic'),cancel=$('benchmark-cancel'),estimate=benchmarkTraffic()
 if(traffic.textContent!==estimate)traffic.textContent=estimate
 const cancelLabel=d.speed?.queue?.running?'取消队列':'取消测速'
 if(cancel.textContent!==cancelLabel)cancel.textContent=cancelLabel
 if(status.textContent!==text)status.textContent=text
 if(error.textContent!==(x?.speedError||''))error.textContent=x?.speedError||''
}
function runBenchmark(mode){
 const x=node(detailId)
 if(activeDialog!=='nodeDetail'||!benchmarkAllowed(x,mode))return
 if(mode==='cancel'&&d.speed?.queue?.running)cancelSpeedQueue()
 else send('benchmark',{id:x.id,mode})
 waitBenchmark51({id:x.id,mode})
 updateBenchmark(x)
}
function detailMetrics(x){
 if(!x)return ''
 const metric=(name,value)=>`<div><small>${name}</small><strong>${value}</strong></div>`
 const ms=measuredMs(x)||x.ms, speed=measuredSpeed(x)
 const samples=(detailSpeedHistory?.history??x.bench?.history??[]).filter(v=>positive(v.speed)).slice(-60).map(v=>v.speed)
 const max=samples.length?Math.max(...samples):1
 const points=samples.map((v,i)=>[i*320/Math.max(1,samples.length-1),73-v*68/max].join(',')).join(' ')
 return `<div class="factsR">
 ${metric('延迟',failedDelay(x)?'无响应':ms>0?ms+' ms':x.fail?'无响应':'未测')}
 ${metric('下载速度',positive(speed)?speedText(speed):x.bench?.failed?'失败':esc(downloadValue(x)))}
 ${metric('连接成功率',percentText(x.success))}${metric('抖动',Number.isFinite(x.jitter)?x.jitter+' ms':'—')}
 ${metric('稳定性',strengthR(x))}${metric('出口地区',esc(x.region||'未知'))}</div>
 <div class="between"><b>近期下载趋势</b><small>${samples.length} 个样本 · MB/s</small></div>
 ${samples.length<2?'<p class="note">至少需要两次有效下载测速。</p>':`<svg class="trendR" viewBox="0 0 320 78" preserveAspectRatio="none" role="img" aria-label="近期下载趋势，最高 ${speedText(max)}"><defs><linearGradient id="trendFill" x2="0" y2="1"><stop stop-color="currentColor" stop-opacity=".25"/><stop offset="1" stop-color="currentColor" stop-opacity="0"/></linearGradient></defs><polygon points="0,78 ${points} 320,78" fill="url(#trendFill)"/><polyline points="${points}" stroke="currentColor" stroke-width="1.6" fill="none"/></svg>`}`
}
function recommendation(x){
 if(!x||x.excluded)return '已排除或线路不可用。'
 if(x.info)return '订阅提示不参与推荐。'
 if(d.dead||!x.ready||x.fail||x.cooling)return '等待后台验证或恢复，当前未推荐。'
 if(x.bench?.lowConfidence||!Number.isFinite(x.rank))return '综合评分依据不足，等待样本。'
 return `${recommended(x)?'推荐：近期响应，综合评分达到 80 分':'近期有响应，综合评分尚未达到 80 分'}（${x.rank} 分）。`
}
function backgroundHealth(x){
 return x?`<p>${latency(x,'status')} · ${age(x)}</p><small>最近后台探测（含失败）</small>${graph(x)}`:''
}
let speedHistoryRead
function readSpeedHistory(ids,onResult){
 if(d.busy||d.dead||speedHistoryRead)return
 const read={generation:d.generation,ids,onResult}
 read.timer=setTimeout(()=>{
  if(speedHistoryRead!==read)return
  speedHistoryRead=null
  onResult([], '读取测速历史超时，请重试。')
 },localReadTimeout)
 speedHistoryRead=read
 send('speedHistory',{ids})
}
function receiveSpeedHistory(reply){
 const read=speedHistoryRead
 if(!read||reply.generation!==read.generation||reply.generation!==d.generation||
  reply.history?.some(row=>!read.ids.includes(row.id)))return
 clearTimeout(read.timer)
 speedHistoryRead=null
 read.onResult(reply.history||[],reply.error)
}
let detailSpeedHistory
function loadDetailSpeedHistory(){
 if(activeDialog!=='nodeDetail'||!node(detailId)||speedHistoryRead||d.busy||d.dead)return
 const id=detailId,load=detailSpeedHistory={}
 $('detail-history-load').disabled=true
 $('detail-history-status').textContent='正在读取测速历史…'
 readSpeedHistory([id],(history,error)=>{
  if(activeDialog!=='nodeDetail'||detailSpeedHistory!==load)return
  if(!error)load.history=history
  $('detail-history-status').textContent=error||'历史已更新。'
  updateNodeDetail()
 })
}
function dailyBenchHistory(history){
 if(!history?.length)return '<p class="note">暂无主动测速历史。</p>'
 const days=new Map()
 for(const {day,ms,speed,success} of history){
  if(day==null)continue
  if(!days.has(day))days.set(day,{ms:[],speed:[],success:[]})
  const point=days.get(day)
  if(positive(ms))point.ms.push(ms)
  if(positive(speed))point.speed.push(speed)
  if(typeof success==='boolean')point.success.push(success?100:0)
  else if(Number.isFinite(success)&&success>=0&&success<=100)point.success.push(success)
 }
 const rows=[...days].sort(([a],[b])=>String(a).localeCompare(String(b))).slice(-30)
 if(!rows.length)return '<p class="note">暂无主动测速历史。</p>'
 const mean=values=>values.length?values.reduce((a,b)=>a+b,0)/values.length:null
 const metrics=[['ms','代理延迟',n=>Math.round(n*10)/10+' ms'],['speed','下载速度（各源日均）',speedText],['success','成功率',n=>Math.round(n*10)/10+'%']]
 const dates=rows.map(([day])=>Date.parse(day))
 const span=dates.at(-1)-dates[0]
 const chart=([key,label,format])=>{
  const values=rows.map(([,point])=>mean(point[key]))
  const max=key==='success'?100:Math.max(1,...values)
  const x=i=>5+150*(span>0&&Number.isFinite(dates[i])?(dates[i]-dates[0])/span:i/Math.max(1,values.length-1))
  const y=v=>39-34*v/max
  const path=values.map((v,i)=>v==null?'':`${i&&values[i-1]!=null&&!(dates[i]-dates[i-1]>86400000)?'L':'M'}${x(i)} ${y(v)}`).join(' ')
  const last=values.at(-1)
  return `<div class="bench-trend ${key}"><small>${label}</small><strong>${last==null?'—':format(last)}</strong>
   <svg viewBox="0 0 160 44" role="img" aria-label="${label}趋势"><path class="bench-axis" d="M5 39H155"/><path d="${path}"/>
   ${values.map((v,i)=>v==null?'':`<circle cx="${x(i)}" cy="${y(v)}" r="2.4"><title>${esc(rows[i][0])} · ${format(v)}</title></circle>`).join('')}</svg></div>`
 }
 return `<div class="bench-trends">${metrics.map(chart).join('')}</div><div class="between bench-dates"><small>${esc(rows[0][0])}</small><small>最近记录 · ${esc(rows.at(-1)[0])}</small></div>
 <details><summary>查看每日实测数据</summary><div class="bench-table"><table><thead><tr><th scope="col">日期</th>${metrics.map(([,label])=>`<th scope="col">${label}</th>`).join('')}</tr></thead><tbody>
 ${rows.slice().reverse().map(([day,point])=>`<tr><th scope="row">${esc(day)}</th>${metrics.map(([key,,format])=>`<td>${point[key].length?format(mean(point[key])):'—'}</td>`).join('')}</tr>`).join('')}</tbody></table></div></details>`
}
function updateNodeDetail(){
 const x=node(detailId)
 if(x&&$('detailNameR')){
  $('detailNameR').textContent=shortName(x)
  const edit=$('aliasEditR')
  if(edit&&edit.dataset.waiting!==undefined&&edit.dataset.waiting===(x.alias||'')){
   edit.hidden=true;delete edit.dataset.waiting
   $('editAliasR')?.focus({preventScroll:true})
  }
 }
 for(const [id,html] of [['detail-metrics',detailMetrics(x)],['detail-health',backgroundHealth(x)],['detail-history',dailyBenchHistory(detailSpeedHistory?.history??x?.bench?.history)],['detail-recommendation',recommendation(x)]]){
   const current=$(id),next=document.createElement('div')
   next.id=id;next.innerHTML=html
   if(id==='detail-history'&&current.querySelector('details[open]'))next.querySelector('details')?.setAttribute('open','')
   sync(current,next)
  }
  const load=$('detail-history-load')
  if(load)load.disabled=!!(d.dead||d.busy||speedHistoryRead||!x)
  updateBenchmark(x)
}
function editNodeRemark(id){
 const x=node(id);if(!x)return
 if(activeDialog!=='nodeDetail'||detailId!==id)details(id)
 const edit=$('aliasEditR')
 edit.hidden=false
 delete edit.dataset.waiting
 $('nodeRemark').value=x.alias||''
 $('nodeRemark').select()
 edit.scrollIntoView({block:'nearest'})
}
function saveNodeRemark(id,generation){
 const x=node(id)
 if(d.busy||generation!==d.generation||!x)return toast('线路正在更新，请重新打开详情','warning')
 const remark=$('nodeRemark').value.trim()
 if(remark.length>40||/[\x00-\x1f\x7f-\x9f]/.test(remark))return toast('备注最多 40 个字符，不能包含控制字符','warning')
 if(remark===(x.alias||''))return $('aliasEditR').hidden=true
 $('aliasEditR').dataset.waiting=remark
 send('nodeRemark',{id,remark})
}
function details(id){
 const x=node(id);if(!x)return
 const active=id===d.active
  detailId=id
  detailSpeedHistory=null
  panel("线路详情",`<div class="between detailTopR"><h2>${marker(x.region)} <span id="detailNameR">${esc(shortName(x))}</span></h2>${btn(x.favorite?'★':'☆',`hide();send('favorite',{id:'${id}'})`,'starR',`aria-label="${x.favorite?'取消收藏':'加入收藏'}"`)}</div>
 <div class="row">${chipR(x)} <small>${esc(x.type)}</small> ${active?'<b class="onR">当前线路</b>':''}</div><div id="detail-metrics">${detailMetrics(x)}</div>
 <div class="row shortcutsR">${['测延迟','测下载','深度测速'].map((label,i)=>btn(label,`planR([detailId],'${['快速','智能','深度'][i]}')`,'outline',busySpeed()||x.excluded||d.dead?'disabled':'')).join('')}</div>
 <div class="routeNowR">${active?'当前主线 · '+policyLabel()+(d.pinned===id?btn('解除固定',"hide();send('auto')",'outline'):btn('固定当前主线',`pin51('${id}')`,'outline')):x.excluded?'该线路已排除。':btn('切换到此线路',`switch51('${id}')`,'solid',d.busy||busySpeed()?'disabled':'')+btn('主备设置',"document.getElementById('moreDetailR').open=true;document.getElementById('routeChoicesR').scrollIntoView()",'outline')}</div>
 <div class="row">${btn('测速历史',"document.getElementById('moreDetailR').open=true;document.getElementById('detail-history').parentElement.scrollIntoView()",'link')}${btn('编辑备注',`editNodeRemark('${id}')`,'link','id="editAliasR"')}${btn('分享',`nodeRequest('nodeShare','${id}')`,'link')}</div>
 <div id="aliasEditR" hidden><label for="nodeRemark">线路备注 · 原名 ${esc(x.name)}</label><input id="nodeRemark" maxlength="40" placeholder="留空恢复原名" oninput="delete $('aliasEditR').dataset.waiting" onkeydown="if(event.key==='Enter'&&!event.isComposing)$('aliasSaveR').click()"><div class="between"><small>仅本机显示，最多 40 个字符</small>${btn('取消',"$('aliasEditR').hidden=true;$('editAliasR').focus()",'link')}${btn('保存',`saveNodeRemark('${id}',${d.generation})`,'solid','id="aliasSaveR"')}</div></div>
 <details id="moreDetailR"><summary>健康、测速明细与线路设置</summary><div class="node-chips">${sourceChip(x.sourceIndex)} ${nodeTags(x)}</div>${quality(x)}
   <details class="speed-detail"><summary>后台健康</summary><div id="detail-health">${backgroundHealth(x)}</div></details>
   ${benchmarkPanel(x)}
   <section class="speed-detail"><h3>主动测速历史</h3><div id="detail-history">${dailyBenchHistory(x.bench?.history)}</div>
   ${d.speed?btn('读取完整历史','loadDetailSpeedHistory()','link',`id="detail-history-load" ${d.dead||d.busy||speedHistoryRead?'disabled':''}`):''}
   <small id="detail-history-status" role="status"></small></section>
   <details class="speed-detail"><summary>推荐原因</summary><small>成功率 30 分 · 下载 25 分 · 延迟 20 分 · 抖动 15 分 · 历史 10 分。缺少样本不补分。</small><div id="detail-recommendation">${recommendation(x)}</div></details>
 <div id="routeChoicesR">${localActions(x)}</div>
 <div class="hint">${d.direct?"<b>直连模式 · 分流暂停，流量直接访问</b>":d.global?"<b>全局模式 · 已接管的公网流量跟随主线路</b>":`<b>跟随主线路</b><br>默认流量${d.settings.Google?'':'、Google / Gemini'}${d.settings.AI?'':'、ChatGPT / Claude'}${d.settings.Google||d.settings.AI?'<br><br><b>保持独立选路</b><br>'+[d.settings.Google?'Google / Gemini':'',d.settings.AI?'ChatGPT / Claude':''].filter(Boolean).join('、'):''}`}</div>
 <p>${policyLabel()}</p>
 ${btn('稳定评分与出口记录  '+ico('right',14),`showLineReport('${id}')`,'outline block')}
 ${!x.excluded&&!active?btn('切换并固定主线',`pin51('${id}')`,'outline block'):''}
 ${x.excluded||active?'':(d.preferred===id?btn('清除第一备用',"hide();send('clearBackup')",'outline block'):d.secondary===id?btn('清除第二备用',"hide();send('clearSecond')",'outline block'):btn('设为第一备用',`hide();send('backup',{id:'${id}'})`,'outline block')+btn('设为第二备用',`hide();send('backup2',{id:'${id}'})`,'outline block'))}
  ${btn('调整排除条件',`filters('${id}')`,'outline block')}<small>收藏仅用于快速查找。探测结果不代表特定服务已登录或可用。</small></details>`,'nodeDetail')
}
function shortName(x){return x.alias||x.name.replace(/[\u{1f1e6}-\u{1f1ff}]/gu,'').trim()||x.name}
function logs(){panel('运行记录',`<p>本次启动的最近 160 条事件</p>${d.log.map(t=>`<div class="log">${esc(t)}</div>`).join('')||'暂无记录'}`,'logs')}
 function exitPanel(){confirmPanel('退出 HiProx','<p>退出会停止后台检测和内核，恢复此前由本程序接管的系统代理。关闭窗口可继续在托盘运行。</p>','退出并恢复代理',ok=>{if(ok)send('quit')})}
function check(id,label,value){return `<label><input type="checkbox" id="${id}" ${value?'checked':''}>${esc(label)}</label>`}
function routing(){
 let p=d.settings
 let sel=(key,label,v,first)=>`<label for="${key}">${label}</label><select id="${key}"><option value="">${first}</option>${options(d.areas,v)}</select>`
  panel('服务分流',`<div class="hint"><b>${d.direct?'直连模式 · 服务分流已暂停':d.global?'全局模式 · 服务分流已暂停':'规则模式 · 按顺序匹配'}</b><p>${d.global?'主线路地区仍然有效。自定义规则和服务分流将在切回规则模式后恢复。':'局域网直连 → 自定义规则 → .cn 直连 → 服务分流 → 国内 IP 直连 → 主线路。命中即停止。'}</p></div>${sel('region','默认线路',p.Region,'自动选择')}${sel('google','Google / Gemini',p.Google,'跟随主线路')}${sel('ai','ChatGPT / Codex / Claude',p.AI,'跟随主线路')}${check('strict','严格锁定指定地区',p.Strict)}<div class="hint">地区按节点名识别。未严格锁定时，指定地区不可用可跨区。</div>`,'routing',
   '<small>修改分流会重新验证线路，已有连接可能需要重连。</small>'+btn('取消','hide()')+btn('保存并验证','setRouting()','solid'))
}
function setRouting(){
  if(d.busy)return
 let args={google:$('google').value,ai:$('ai').value,region:$('region').value,strict:$('strict').checked}
 hide();send('routing',args)
}
function filters(id){
 draft=new Set(d.settings.Exclude)
 let types=[...new Set(lines.map(x=>x.type))]
 let labels=[...d.areas.map(t=>'地区/'+t),...types.map(t=>'协议/'+t),'提示信息','重复节点','入口重复','出口重复']
 let group=(arr)=>arr.map(t=>`<label><input type="checkbox" data-ex="${esc(t)}" ${draft.has(t)?'checked':''} onchange="updateFilter(this)">${t==='重复节点'?'配置重复':esc(t.replace(/^(地区|协议)\//,''))}</label>`).join('')
  panel('排除设置',`<p>勾选后不再参与自动选择。按名称识别地区，也会排除配置相同的别名。</p><h3>地区</h3><div class="choices">${group(labels.slice(0,d.areas.length))}</div><h3>协议与其他</h3><div class="choices">${group(labels.slice(d.areas.length,-3))}</div><h3>重复节点</h3><div class="choices">${group(labels.slice(-3))}</div><details><summary>出口查询与隐私</summary><p>入口按解析 IP 和端口比较。勾选出口重复后，通过各节点访问 api.ipify.org 查询公网 IP。优先保留当前线路，未能确认的保留。后台检测期间结果会更新。</p></details><h3>名称关键词</h3><input id="words" placeholder="用逗号分隔" value="${esc(d.settings.Keywords)}"><h3>单独排除</h3><input id="find" placeholder="搜索线路" oninput="filterNames()" value="${esc(node(id)?.name)}"><div id="names"></div>`,'filters',
   `<small id="filterImpact">新配置通过验证后生效，已有连接可能需要重连。</small><div class="dialog-footer-controls" id="filterActions">${btn('清空所有选择','reviewClearEx(true)','link','id="filterClear"')}${btn('取消','hide()')}${btn('保存并验证','applyEx()','solid')}</div>
   <div class="dialog-footer-controls" id="clearExPrompt" hidden><small>清空将移除草稿中的所有排除条件和关键词。保存后，原先排除的线路可能重新参与选线。</small>${btn('取消','reviewClearEx(false)','outline','id="clearExCancel"')}${btn('确认清空','clearEx()','solid dialog-danger')}</div>`)
 filterNames()
}
function updateFilter(el){el.checked?draft.add(el.dataset.ex):draft.delete(el.dataset.ex)}
function reviewClearEx(open){
 $('clearExPrompt').hidden=!open
 $('filterActions').hidden=$('filterImpact').hidden=open
 $(open?'clearExCancel':'filterClear').focus()
}
function clearEx(){
 draft.clear()
 $('words').value=''
 document.querySelectorAll('aside [data-ex]').forEach(x=>x.checked=false)
 reviewClearEx(false)
}
function filterNames(){
 let q=$('find').value.toLowerCase()
 $('names').innerHTML=lines.filter(x=>(x.name+x.source+sourceLabel(x)).toLowerCase().includes(q)).map(x=>`<label><input type="checkbox" data-ex="${esc(x.key)}" ${draft.has(x.key)?'checked':''} onchange="updateFilter(this)"><span>${short(x)}${sourceChip(x.sourceIndex)}</span></label>`).join('')||'<p>暂无匹配线路</p>'
}
function applyEx(){if(d.busy)return;let keywords=$('words').value;hide();send('filters',{keywords,exclude:[...draft]})}
let shareIndex=-1,requestId=0,shareTimer
function forgetSecret(){
 clearTimeout(shareTimer)
 requestId++
 if(activeDialog!=='share')return
 $('secret').textContent=''
 $('maskAction').hidden=true
}
function showShare(index){
 const s=d.sources[index]
 if(!s?.remote)return
  panel('查看与分享',`<h3>${esc(s.remark||s.name)}</h3><p class="warnshare">订阅链接和二维码可能包含访问令牌。拿到它的人可能使用你的套餐流量，请只分享给可信的人。</p>
 <div class="between"><label>订阅 URL</label>${btn('隐藏','forgetSecret()','link','id="maskAction" hidden')}</div>
 <div id="secret" aria-live="polite"></div>
 <div class="shareactions">${btn('显示完整链接',"askShare('show')",'outline')}${btn('复制链接',"askShare('copy')",'solid')}${btn('分享二维码',"askShare('qr')",'outline')}</div>
 <p class="note">二维码仅在本机生成。显示 60 秒后或切出窗口时自动隐藏。复制的链接仍会留在剪贴板中。</p>`,'share')
  shareIndex=index
  forgetSecret()
}
function askShare(action){
 if(activeDialog!=='share'||d.busy)return
 forgetSecret()
 send('share',{action,index:shareIndex,token:requestId})
}
function shareReply(m){
 if(activeDialog!=='share'||m.token!==requestId||m.generation!==d.generation||m.index!==shareIndex)return
 const el=$('secret')
 if(m.action==='show'){
  const field=document.createElement('textarea')
  field.autocomplete="off";field.readOnly=true;field.value=m.data;field.rows=5;field.spellcheck=false;field.setAttribute('aria-label','完整订阅链接')
  el.replaceChildren(field)
 }else if(m.action==='qr'){
  const img=document.createElement('img');img.alt='订阅二维码';img.src='data:image/png;base64,'+m.data
  el.replaceChildren(img)
 }else return
 $('maskAction').hidden=false
 shareTimer=setTimeout(forgetSecret,60000)
}
function copyRuntimePort(){
 if(runtimeAddress())send('copyRuntimePort',{port:d.port})
}
function refreshFoot(){
 const foot=$('foot'),running=String(!d.dead)
 if(foot.dataset.running===undefined){
  foot.innerHTML=`<div class="foot-controls">
  ${btn('<span id="foot-core-name"></span><span id="foot-status"></span>','runtimeDetails()','foot-core','id="foot-core" aria-haspopup="dialog" title="运行详情"')}
  ${btn('<span>端口</span><bdi id="foot-address"></bdi>','copyRuntimePort()','foot-port','id="foot-port" title="复制本地代理地址"')}
  ${btn('<span>连接数</span><span id="foot-count"></span>',"go('connections','monitor-title')",'foot-count','title="查看活动连接"')}
  </div><div class="foot-rates">
  <span class="foot-down"><span aria-hidden="true">↓</span> <span>下载</span> <bdi id="foot-down"></bdi></span>
  <span class="foot-up"><span aria-hidden="true">↑</span> <span>上传</span> <bdi id="foot-up"></bdi></span>
  </div>`
 }
 if(foot.dataset.running!==running){
  foot.dataset.running=running
  $('foot-status').textContent=runtimeStatus()
 }
 const address=runtimeAddress()
 const port=$('foot-port'),disabled=String(!address)
 if(port.getAttribute('aria-disabled')!==disabled)port.setAttribute('aria-disabled',disabled)
 for(const [id,text] of [
  ['foot-core-name',runtimeCoreLabel()],['foot-address',address||'—'],
  ['foot-count',String(d.dead?'—':d.count??'—')],
  ['foot-down',d.dead?'—':d.down||'—'],['foot-up',d.dead?'—':d.up||'—']
 ]){
  const el=$(id)
  if(el.textContent!==text)el.textContent=text
 }
}
function render(){
 const focused=document.activeElement
 if(document.body.dataset)document.body.dataset.page=page;appearance();header();$('app').innerHTML=({connections:monitorPage,stats:statsPage,vault:vaultPage,events:eventsPage,tools:toolsPage,home,rules:rulesView,lines:linesView,settings,subs,diagnostics:()=>diagnostics()+extraTabs()})[page]();list()
 if(page==='stats')monitorRefresh()
 if(page==='vault')vaultRefresh()
 appUpdateFocus(focused)?.focus()
}
window.addEventListener('error',e=>{if(window.chrome?.webview)window.chrome.webview.postMessage({op:'error',line:e.lineno})})
// Keep focused controls and open lists in place while live metrics change.
function sync(el,src){
 if(!el||!src)return
 if(el.nodeType!==src.nodeType||el.nodeName!==src.nodeName){el.replaceWith(src.cloneNode(true));return}
 if(el.nodeType===3){if(el.data!==src.data)el.data=src.data;return}
 if(el.nodeType!==1)return
 if(el.isEqualNode?.(src))return
 if(el.id==='pickCount51')el.max=src.max
 if(el.tagName==='INPUT'||el.tagName==='SELECT')return
 if(el.classList?.contains('marks')&&src.classList.contains('marks'))return
 if(el.tagName==='svg'&&el.classList.contains('scene')&&el.dataset.area===src.dataset.area)return
 for(const a of Array.from(el.attributes))if(!src.hasAttribute(a.name))el.removeAttribute(a.name)
 for(const a of src.attributes)if(el.getAttribute(a.name)!==a.value)el.setAttribute(a.name,a.value)
 while(el.childNodes.length>src.childNodes.length)el.lastChild.remove()
 Array.from(src.childNodes).forEach((child,i)=>el.childNodes[i]?sync(el.childNodes[i],child):el.append(child.cloneNode(true)))
}
let lineReport,exitLookup,reportSequence=0
function showLineReport(id){
 if(d.busy||exitLookup||!node(id)||lineReport?.id===id)return
 panel('线路稳定性','<div id="lineReportBody"></div>','lineReport')
 lineReport={id,generation:d.generation}
 readLineReport()
}
function readLineReport(){
 const request=lineReport
 if(activeDialog!=='lineReport'||!request||request.phase==='reading'||d.busy||exitLookup||
    request.generation!==d.generation||!node(request.id))return
 request.phase='reading'
 $('lineReportBody').innerHTML='<p role="status">正在读取本地记录…</p>'
 request.timer=setTimeout(()=>{
  if(lineReport!==request||request.generation!==d.generation)return
  request.phase='timeout'
  $('lineReportBody').innerHTML='<p role="status">读取线路稳定性本地记录超时。</p>'+
   btn('重试读取','readLineReport()','outline','id="lineReportRetry"')+
   btn('返回节点详情',`details('${request.id}')`,'link block')
  refreshLineReportRetry()
 },localReadTimeout)
 request.serial=++reportSequence
 send('stability',{id:request.id,request:request.serial})
}
function refreshLineReportRetry(){
 if(lineReport?.phase==='timeout')$('lineReportRetry').disabled=!!(d.busy||exitLookup||!node(lineReport.id))
}
function lookupLineReportExit(){
 if(lineReport?.phase!=='ready'||d.busy||exitLookup||d.dead)return
 const x=node(lineReport.id)
 if(!x||x.excluded)return
 const owner=exitLookup=lineReport
 $('lineReportLookup').disabled=true
 lineReport.serial=++reportSequence
 send('lookupExit',{id:lineReport.id,request:lineReport.serial})
 setTimeout(()=>{
  if(exitLookup===owner)finishExitLookup()
 },15000)
}
function finishExitLookup(){
 if(lineReport===exitLookup)$('lineReportLookup').disabled=!!(d.dead||node(lineReport.id)?.excluded)
 exitLookup=null
}
function reportResult(r){
 if(d.generation!==r.generation||r.request!==lineReport?.serial)return
 const lookup=exitLookup?.id===r.id&&exitLookup.generation===r.generation
 if(lookup){
  const owner=exitLookup
  finishExitLookup()
  if(lineReport!==owner)return
 }else if(lineReport?.phase!=='reading')return
 if(activeDialog!=='lineReport'||lineReport?.id!==r.id||!node(r.id))return
 clearTimeout(lineReport.timer)
 lineReport.phase='ready'
  const x=node(r.id),entries=r.entries||[],ip=entries[0],pct=r.n?Math.round(100*r.good/r.n)+'%':'—'
  const rating=!Number.isFinite(r.week)||!(r.observations>=2)?'样本不足':r.week===0?'未观察到变化':r.week<3?'偶有变化':'频繁变化'
  const changes=[Number.isFinite(r.day)?`24 小时内变化 ${r.day} 次`:'',Number.isFinite(r.week)?`7 天内 ${r.week} 次`:''].filter(Boolean).join(' · ')
  $('lineReportBody').innerHTML=`<div class="between"><b>${short(x)}</b><b class="tag">${r.score==null?'采样中':r.score+' 分'}</b></div>
  <p>${r.n??'—'} 次探测 · 成功 ${pct} · 平均 ${r.good&&Number.isFinite(r.mean)?r.mean+' ms':'—'} · 抖动 ${r.good>1&&Number.isFinite(r.jitter)?r.jitter+' ms':'—'}</p>
  <small>近 7 个 UTC 日${Number.isFinite(r.sites)?` · 已归属的网站检测 ${r.sites} 次`:''}${r.sites&&Number.isFinite(r.rate)?' · 可用 '+r.rate+'%':''}。至少 3 次探测后评分，缺项按已有权重折算。</small>
 ${r.required?'<p class="hint">故障冷却剩余 '+r.cooldown+' 分钟 · 连续成功 '+r.recover+' / '+r.required+' 次</p>':''}
 <div class="hint"><b>出口 IP · ${rating}</b><p>${ip?esc([ip.ip,ip.region,ip.provider,ip.asn].filter(Boolean).join(' · ')):'尚未观测'}</p>
  ${changes?`<small class="report-period">${changes}</small>`:''}${ip&&Number.isFinite(r.since)&&r.seen?`<small class="report-period">本次观测跨度 ${r.since} 分钟 · 最后观测 ${esc(r.seen)}</small>`:''}</div>
 ${r.error?'<p role="alert">'+esc(r.error)+'</p>':''}
   ${btn('检测此节点出口和 ASN','lookupLineReportExit()','outline block',`id="lineReportLookup" ${x.excluded||d.dead?'disabled':''}`)}
 <small>通过该节点访问 ipwho.is 查询出口及运营商。不会切换主线。主线自动监测在首页设置。</small>
 <details><summary>评分依据与出口历史</summary><p>成功率 35% · 出口稳定 25% · 抖动 15% · 网站可用 15% · 平均延迟 10%。观测之间可能发生未记录的变化。</p>
  ${entries.map(v=>'<p>'+esc([v.time,v.ip,v.region,v.provider,v.asn].filter(Boolean).join(' · '))+'</p>').join('')||'暂无记录'}</details>
  ${btn('返回节点详情',`details('${r.id}')`,'link block')}`
}
function receive(next){
 if(next.kind==='speedResults'){
  if(next.generation===d.generation&&next.started===d.speed?.queue?.started)showQueueResults(d.speed.queue,next.rows)
  return
 }
 if(next.kind==='speedHistory'){receiveSpeedHistory(next);return}
 if(next.kind==='notice'){displayNotice(next);return}
 if(next.kind==='appUpdateOffer'){showAppUpdate(next);return}
 if(next.kind==='intake'){intakeResult(next);return}
 if(next.kind==='lineReport'){reportResult(next);return}
 if(next.kind==='removeConfirmation'){
  confirmPanel('移除订阅',`<p>从 HiProx 移除「${esc(next.name)}」？</p><p class="dialog-message">${esc(next.impact)}</p>`,'确认移除',accepted=>{
   window.chrome.webview.postMessage({op:'removeAnswer',id:next.id,accepted})
  })
  removalPrompt=next.id
  return
 }
 if(next.kind==='cancelRemoval'){
  if(removalPrompt===next.id)hide()
  return
 }
 if(next.kind==='preferencesSaved'){dirty=false;return}
 if(next.kind==='rulePreview'||next.kind==='rulesSaved'){ruleReply(next);return}
 if(next.kind==='conceal'){forgetSecret();vaultClearFields();if(['intake','exportNode'].includes(activeDialog))hide();return}
 if(next.kind==='share'){shareReply(next);return}
 if(waitingUdp&&!next.busy&&d?.busy)waitingUdp=false
 let first=prevGen!==next.generation,was=d
 const sameLines=first&&next.lineSession&&was?.lineSession===next.lineSession
 if(sameLines&&activeDialog==='planR'&&planState)planState.generation=next.generation
   if(next.releaseNotes==null&&was?.updateVersion===next.updateVersion)next.releaseNotes=was?.releaseNotes
   d=next;pendingBenchmark=undefined;
   if(!first&&was?.speed?.queue?.running&&d.speed?.queue&&!d.speed.queue.running)toast('测速'+queueOutcome(d.speed.queue)+'，在线路页查看上次结果')
   if(first){
    if(!sameLines){rates=[];speedSelection.clear();speedPicking=false;onlySelected51=false}
    clearTimeout(speedHistoryRead?.timer);speedHistoryRead=null
   }
 const updateWasPending=appUpdatePending
 if(!d.busy)appUpdatePending=false
  if(d.on&&!d.dead&&Number.isFinite(d.rateDown)&&Number.isFinite(d.rateUp)&&Date.now()-lastRate>=900){
   lastRate=Date.now();rates.push([d.rateDown,d.rateUp]);if(rates.length>60)rates.shift()
  }
  if(!d.on||d.dead)rates=[]
 if(JSON.stringify(was?.ui)!==JSON.stringify(d.ui))appearance()
  if(first||!(d.speedBusy||d.speed?.queue?.running||d.scanning))frozenList=null
  lines=d.lines||[];index=Object.fromEntries(lines.map(x=>[x.id,x]))
  for(const id of speedSelection)if(!node(id)||node(id).excluded)speedSelection.delete(id)
   if(sourcePick>=0&&was?.sources&&was.sources[sourcePick]?.name!==d.sources[sourcePick]?.name){
    const oldName=was.sources[sourcePick]?.name
    const matches=d.sources.map((s,i)=>s.name===oldName?i:-1).filter(i=>i>=0)
    sourcePick=matches.length===1?matches[0]:-1
   }
   if(first){prevGen=d.generation;resetStatsRead();leaveVault();exitLookup=null;if(area>=0&&!lines.some(x=>inSource(x)&&!x.excluded&&x.region===d.areas[area]))area=-3;if(activeDialog&&!['appUpdate','runtime'].includes(activeDialog)&&!(sameLines&&['planR','queueResults'].includes(activeDialog)))hide()}
  if(activeDialog==='lineReport'){
   if(!node(lineReport.id))hide()
   else refreshLineReportRetry()
  }
  if(exitLookup&&was?.busy&&!d.busy)finishExitLookup()
  if(vaultPending||vaultRead||(!first&&page==='vault'))vaultRefresh()
 if(was&&page!=='lines'&&was.updateVersion===d.updateVersion){
  const q=d.speed?.queue
  if(!!was.speed?.queue?.running!==!!q?.running)header()
  else if(q?.running&&$('queue51'))$('queue51').textContent='测速 '+q.done+'/'+q.total
 }
 if(was&&was.updateVersion!==d.updateVersion){
  header()
  if(activeDialog==='releaseNotes')hide()
 }
 if(activeDialog==='releaseNotes'&&was){
  if(was.updateStatus!==d.updateStatus)$('releaseStatus').textContent=d.updateStatus||''
  if(was.releaseNotes!==d.releaseNotes)$('releaseNotes').textContent=releaseText(d.releaseNotes)
  const action=$('releaseAction')
  if(action)action.disabled=!!d.downloading
 }
 if(was&&(was.updateVersion!==d.updateVersion||updateWasPending!==appUpdatePending||was.downloading!==d.downloading||was.updateStatus!==d.updateStatus||
  was.autoUpdates!==d.autoUpdates||was.updateReady!==d.updateReady||was.updateFailed!==d.updateFailed||was.legacyBuild!==d.legacyBuild))refreshAppUpdateEntry()
 if(page==='settings'&&was&&was.supportUrl!==d.supportUrl){
  const before=supportUrl(was),after=supportUrl(d)
  if(Boolean(before)!==Boolean(after))$('supportEntry').innerHTML=supportEntry()
  if(activeDialog==='support'&&before!==after)hide()
 }
 // The desktop bridge clears each notice after sending it, so identical notices can be separate events.
  if(page==='settings'){
   refreshLocalPort()
   const budget=$('speed-pref-budget')
   if(budget&&d.speed&&budget.textContent!==speedBudgetSummary())budget.textContent=speedBudgetSummary()
  }
 if(activeDialog==='strategy')refreshStrategy()
 if(activeDialog==='intake')syncIntakeCommit()
 if(d.notice)toast(d.notice)
 $('busy').hidden=!d.busy
 refreshFoot()
 if(activeDialog==='runtime'&&(was?.dead!==d.dead||was?.port!==d.port||was?.elevated!==d.elevated||
  JSON.stringify(was?.runtime)!==JSON.stringify(d.runtime)))$('runtime-rows').innerHTML=runtimeReadings()
 if(activeDialog==='nodeDetail'){updateNodeDetail();return}
 if(!first&&was&&['connections','stats','events','tools','vault'].includes(page)){
 if(!activeDialog){
 if(page==='connections'||page==='stats')monitorRefresh()
  if(page==='events'&&(JSON.stringify(was.log)!==JSON.stringify(d.log)||JSON.stringify(was.health?.history)!==JSON.stringify(d.health?.history)))refreshEvents()
 if(page==='tools'&&was.busy&&!d.busy)render()
 }
 return
 }
 if(!first&&was&&JSON.stringify(was.ui)!==JSON.stringify(d.ui)&&!dirty&&!activeDialog&&page!=='rules'){render();return}
 if(page==='settings'&&dirty){
  if(was?.ui?.Theme!==d.ui?.Theme||was?.settings?.LineView!==d.settings.LineView||was?.system!==d.system||was?.tun!==d.tun||was?.direct!==d.direct||was?.global!==d.global||first){
   const keep=['boot','connect','auto','interval','notify','warn','parallel','timeout'].map(id=>[$(id).type==='checkbox'?'checked':'value',id])
   const values=keep.map(([prop,id])=>$(id)[prop])
   render();keep.forEach(([prop,id],i)=>$(id)[prop]=values[i]);$('savePrefs').disabled=false;$('prefNote').textContent='有未保存的更改'
  }
  return
 }
 if(page==='rules'&&was){if(first)render();syncRuleContext(was);return}
 if(!first&&page==='lines'&&was&&JSON.stringify(was.sources)!==JSON.stringify(d.sources)){
  const menu=$('sourcePick');if(menu)menu.outerHTML=sourceMenu()
 }
 if(first||!was||!d.busy&&page==='subs'&&(was.busy!==d.busy||JSON.stringify(was.sources)!==JSON.stringify(d.sources))){render();return}
 if(activeDialog==='site'){updateSiteDetail();return}
 if(activeDialog)return
 if(page==='settings'){if(was?.ui?.Theme!==d.ui?.Theme||was?.settings?.LineView!==d.settings.LineView||was?.busy&&!d.busy&&!dirty||was?.system!==d.system||was?.tun!==d.tun)render();return}
 if(page==='subs'){
  if(subKey(was)!==subKey(d)){
   const expanded=[...document.querySelectorAll('.feedsR details')].map(el=>el.open)
   render()
   document.querySelectorAll('.feedsR details').forEach((el,i)=>el.open=!!expanded[i])
  }
  return
 }
 if(page==='lines'){
  if(was?.settings?.LineView!==d.settings.LineView||was?.settings?.Compact!==d.settings.Compact){render();return}
  list(true)
  let tmp=document.createElement('div');tmp.innerHTML=linesView()
   const region=document.querySelector('.area51'),source=tmp.querySelector('.area51')
   if(region&&source&&region!==document.activeElement&&!region.isEqualNode(source))region.replaceWith(source)
   for(let cl of ['.linehead','#speedQueueBar'])sync(document.querySelector(cl),tmp.querySelector(cl))
  return
 }
 let tmp=document.createElement('main');tmp.id='app';tmp.innerHTML=page==='home'?home():page==='diagnostics'?diagnostics()+extraTabs():linesView();sync($('app'),tmp)
}
window.chrome.webview.addEventListener('message',e=>receive(e.data))
window.chrome.webview.postMessage({op:'ready'})
