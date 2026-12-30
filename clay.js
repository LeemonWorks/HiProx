const clayWrap=html=>`<div class="clayScope"><div class="c">${html}</div></div>`
const clayButton=(title,svg,fn)=>btn(svg==='search'?ico('search',19):artIcon(svg,19),fn,'round',`title="${esc(title)}" aria-label="${esc(title)}"`)
let clayPage
function header(){
 if(page!==clayPage){document.body.scrollTop=0;clayPage=page}
 const active=({vault:'settings',tools:'diagnostics',events:'diagnostics'})[page]||page
 const actions=(d.speed?.queue?.running&&page!=='lines'?btn('测速 '+d.speed.queue.done+'/'+d.speed.queue.total,"go('lines')",'link','id="queue51"'):'')+(d.updateVersion?btn('↑ '+esc(d.updateVersion),'openUpdateNotes()','release-tag','aria-label="更新说明 '+esc(d.updateVersion)+'" title="更新说明"'):'')+(page==='lines'?'<div id="viewsR" data-view="'+lineView51()+'">'+viewR()+'</div>':actionsR())+(page==='home'?clayButton('设置','gear',"go('settings')"):'')+controlsR()
 const dock=menu.map(([p,t,k])=>btn(ico(k,19)+`<span>${t}</span>`,`go('${p}')`,active===p?'active':'',`title="${t}" aria-label="${t}" ${active===p?'aria-current="page"':''}`)).join('')
 $('hdr').innerHTML=`<div class="c"><div class="row mast"><div class="title51">${({connections:"活动连接",diagnostics:"网络诊断",tools:"工具箱",events:"时间线",vault:"备份与恢复"})[page]||menu.find(([p])=>p===active)?.[1]} ${page==='lines'?'<small id="totalR"></small>':''} ${btn('ⓘ','pageHelp51()','helpBtn51','title="使用说明" aria-label="使用说明"')}</div><div class="tools flex">${actions}</div></div><div class="dock"><div class="brand flex">${artLogo}HiProx</div>${btn(ico('search',17)+' 搜索','palette()','searchR','title="搜索功能或线路"')}<nav aria-label="主导航">${dock}</nav><div class="theme51">${['light','dark','system'].map((v,i)=>btn(['☼','☾','▣'][i],`saveUi({Theme:'${v}'})`,d.ui?.Theme===v?'active':'',`title="${['浅色','深色','跟随系统'][i]}" aria-pressed="${d.ui?.Theme===v}"`)).join('')}</div><small class="verR">HiProx ${appVersion}</small></div></div>`
}
const mainExitLabels={
 Baseline:'首次观测',Same:'最近两次检测的出口 IP 相同',AddressChanged:'同节点 IP 变化',
 FamilyChanged:'IPv4 / IPv6 切换',RouteBaseline:'线路变化 · 已重建基线',
 Failed:'检测失败 · 无法确认',Gap:'观测间断 · 无法确认'
}
function exitDialog(){
 const x=d.mainExit||{}
 const evidence=s=>esc([new Date(s.at).toLocaleString(),s.family,s.ip||s.state,s.region].filter(Boolean).join(' · '))
 const finding=!d.on?'系统代理和 TUN 均未接管':mainExitLabels[x.kind]||'尚未检测'
 const detail={
  Same:'两次检测结果相同，无法据此判断长期稳定性。',
  AddressChanged:'两次检测使用同一主线路节点，地址族相同，返回的 IP 不同。',
  FamilyChanged:'同一主线路节点的两次检测返回了不同的地址族。',
  RouteBaseline:'主线路节点、选线状态或内核实例已变，本次结果作为新基线。',
  Gap:x.at?'此前观测已中断，本次结果作为新基线。':'此前观测已中断，等待重新检测。'
 }[x.kind]
 panel('主线路出口',`<p><strong>${esc(finding)}</strong>${x.stale?' · 上次检测已过期':''}</p>
 ${d.on&&detail?`<p>${detail}</p>`:''}
 ${d.on&&x.at?`<p>检测节点：${esc(x.node)}<br>最近一次：${evidence(x)}${x.previous?`<br>上一次：${evidence(x.previous)}`:''}</p>`:''}
 <p>通过当前主线路向 Cloudflare 请求公开的出口信息。单独分流的网站可能使用其他出口。检测结果仅供观察，变化不会触发换线。</p>
 ${btn(x.running?'检测中':'立即检测',"hide();send('mainExit')",'solid block',!d.on||!x.ready||x.running?'disabled':'')}
 <label for="mainPeriod">自动检测间隔</label><select id="mainPeriod">${[0,30,60,120,300].map(n=>`<option value="${n}" ${n===(x.period||0)?'selected':''}>${n?n+' 秒':'仅手动'}</option>`).join('')}</select>${btn('保存间隔',`send('mainPeriod',{seconds:+$('mainPeriod').value});hide()`,'outline block')}${btn('详细诊断',"go('diagnostics')",'link block')}`)
}
function mainBadge(){
 const x=d.mainExit||{},ip=d.on&&x.ip
 const label=!d.on?'未接管':x.running?'检测中':x.stale?'已过期':mainExitLabels[x.kind]||'点击检测'
 const tone=x.running?'neutral checking':x.stale?'neutral stale':'neutral'
 const checkedAt=d.on&&x.at?new Date(x.at):null
 const timestamp=checkedAt&&Number.isFinite(+checkedAt)?siteLastCheck(checkedAt.toLocaleTimeString()):''
 return btn(`<span class="world">${artIcon('globe',21)}</span><span class="addr">主线路出口 IP<strong>${esc(ip||'—')}</strong></span><span class="exit-reading"><span class="ok ${tone}">${esc(label)}</span>${timestamp}</span>${artIcon('arrow',16)}`,'exitDialog()','exit',`title="${esc(ip||'主线路出口')} · ${esc(label)}"`)
}
function clayModes(){
 return `<div class="modes flex" title="${d.global?'全局 · 服务分流暂停':'路由模式'}">${modeTabs()}${btn(`TUN<i class="toggle ${d.tun?'yes':''}"></i>`,'tunDialog()','tun',`aria-pressed="${!!d.tun}" title="TUN ${d.tun?'已开启':'已关闭'}" ${d.dead&&!d.tun?'disabled':''}`)}${btn(artIcon('dots',19),'modeHelp()','glyph','title="区别说明" aria-label="区别说明"')}</div>`
}

function clayRateTrend(){
 const samples=rates.slice(-60)
 if(!d.on||d.dead||!d.down||!d.up||d.down==='—'||d.up==='—'||samples.length<2)return ''
 const values=samples.flat()
 if(!values.every(v=>Number.isFinite(v)&&v>=0))return ''
 const peak=Math.max(1,...values)
 const lines=[0,1].map(i=>`<polyline points="${samples.map((pair,j)=>`${2+92*j/(samples.length-1)},${18-16*pair[i]/peak}`).join(' ')}"/>`).join('')
 return `<svg class="rateTrend" role="img" viewBox="0 0 96 20"><title>最近 ${samples.length} 次流量采样：绿色下载，蓝色上传</title><defs><linearGradient id="rateShade" x2="0" y2="1"><stop stop-color="#40b785" stop-opacity=".26"/><stop offset="1" stop-color="#40b785" stop-opacity="0"/></linearGradient></defs><polygon fill="url(#rateShade)" points="2,19 ${samples.map(([v],i)=>(2+92*i/(samples.length-1))+','+(18-16*v/peak)).join(' ')} 94,19"/>${lines}</svg>`
}
function clayHero(a,fresh,status,tip){
 if(fresh)return clayWrap(`<section class="panel homeSetup"><h1>开始使用 HiProx</h1>
  <ol>
   <li><b>添加来源</b><p>支持订阅链接、本地 YAML 和单个节点。</p></li>
   <li><b>等待线路验证</b><p>导入后会自动探测候选线路，可在线路页查看结果。</p></li>
   <li><b>开启流量接管</b><p>线路就绪后，在首页手动开启系统代理，或按需开启 TUN。</p></li>
  </ol>${btn('添加订阅或节点','addSource()','change',d.busy?'disabled':'')}</section>`)

 const time=[Math.floor(d.seconds/3600),Math.floor(d.seconds/60)%60,d.seconds%60].map(n=>String(n||0).padStart(2,'0')).join(':')
 const power=d.system?'关闭系统代理':d.tun?'管理 TUN · 开启系统代理请前往设置':'开启系统代理'
 const state=d.tun&&!d.system&&!a?.fail?'TUN 已开启':status
 const disabled=!d.system&&!d.tun&&!usable(a)
 const strat=d.paused?'主线已暂停':d.pinned?'手动固定':strategyModeLabel(d.strategy?.Mode)
 const routeName=d.dead?'内核未就绪':!a?'正在寻找线路':short(a)
 const title=a?esc(a.name+' · '+sourceLabel(a)+' · '+age(a)):esc(tip)
 return `<section class="hero51">${waveR()}<div class="route">
 <div class="row" title="${esc(tip)}"><b>●　${d.direct?"直连模式":state}　·</b>${btn(strat,'strategyDialog()','heroLink51',`title="${esc(policyLabel())}"`)}</div>
 ${btn((a?marker(a.region):'')+`<strong>${routeName}</strong>`,a?`details('${a.id}')`:"go('lines')",'name51',`title="${title}"`)}
 <div class="row">${a?esc(sourceLabel(a))+'　·　'+(a.ms>0?esc(a.ms)+' ms':'—'):'请检查订阅与运行记录'}</div>
 </div><div class="mainActions">${btn('换线路 ⇄',"go('lines')",'heroLink51')+btn('备用 '+(backups().slice(0,2).map(x=>esc(x.region)).join(' / ')||'未指定')+' ﹀','strategyDialog()','heroLink51')}
 ${d.failover&&node(d.failover.from)?btn('备用驻留 · 查看原线路',`details('${d.failover.from}')`,'heroLink51'):''}</div>
 ${btn(artIcon('power',38),d.tun&&!d.system?'tunDialog()':"send('power')",'power51',`title="${power}" aria-label="${power}" aria-pressed="${!!d.system}" ${disabled||d.busy?'disabled':''}`)}</section>`
}
function traffic51(){
 return btn(`<b>全局实时流量</b><div class="flow51">↓ ${esc(d.dead?'—':d.down||'—')}　<span>↑ ${esc(d.dead?'—':d.up||'—')}</span></div>${clayRateTrend()||'<small>等待流量采样</small>'}`,"go('connections')",'flowPanel51','title="查看活动连接"')
}
function frequent51(){
 const pool=[...new Set([node(d.active),...lines.filter(x=>x.favorite),...backups(),...lines.filter(x=>x.ready)])].filter(x=>x&&!x.excluded).slice(0,4)
 return `<section class="panel frequent51"><div class="between"><h2>常用线路</h2>${btn('全部 '+lines.length+' 条 '+ico('right'),"go('lines')",'link')}</div>${pool.map(x=>`<div class="favRow51">${btn(marker(x.region)+short(x),`details('${x.id}')`,'nameR')+chipR(x)+nodeReadings(x)}<span class="actR">${commandsR(x)}</span></div>`).join('')}</section>`
}
let sitePage=0,siteOrderKey=''
function claySites(){
 const w=d.websites
 if(!w)return ''
 const selected=w.sites.filter(x=>x.selected),active=w.ready??(d.active&&!d.dead)
 const cards=selected.map(s=>{
   const {stamp,...reading}=siteReading(s)
   const {state,tone,speed}=active?reading:{state:d.on?'未检测':'待连接',tone:'idle',speed:''},ok=['good','redirect'].includes(tone)
   const pending=active&&s.pending
  const text=ok&&speed?(tone==='redirect'?'↗ ':'')+speed:state
  const ms=s.result?.Ms||0
  const rank=ms>(d.ui?.Slow||1800)?'bad':ms>(d.ui?.Good||900)?'amber':ms>(d.ui?.Fast||300)?'normal':''
   const status=pending?'testing':ok?rank:tone==='bad'?'bad':tone==='warn'?'amber':'idle'
   return btn(`<span class="mark">${siteIcon(s)}</span><span class="serviceName">${esc(s.name)}</span><b class="${status}">${esc(text)}</b>${siteLastCheck(stamp)}`,'siteDetail(this.dataset.host)','service',`data-host="${esc(s.host)}" title="${esc(s.host)} · ${esc(state)}"`)
 })
 const count=Math.ceil(cards.length/6),key=selected.map(s=>s.host).join(' ')
 if(key!==siteOrderKey){sitePage=0;siteOrderKey=key}
 const sheets=Array.from({length:count},(_,i)=>`<div class="siteSheet" ${sitePage===i?'':'inert aria-hidden="true"'}>${cards.slice(i*6,i*6+6).join('')}</div>`).join('')
 const dots=Array.from({length:count},(_,i)=>btn('',`showSitePage(${i})`,'siteDot',`aria-label="第 ${i+1} 组，共 ${count} 组" aria-current="${i===sitePage}"`)).join('')
 const pager=count>1?`<div class="sitePager">${btn(artIcon('arrow',15),'slideSites(-1)','glyph prev','aria-label="上一组"'+(sitePage===0?' disabled':''))}${dots}${btn(artIcon('arrow',15),'slideSites(1)','glyph','aria-label="下一组"'+(sitePage===count-1?' disabled':''))}</div>`:''
 return clayWrap(`<section class="services"><div class="row"><div class="flex"><h2 title="常用服务">网站连通性</h2>${btn(artIcon('gear',15)+(w.interval?w.interval+' 秒':'手动'),'siteSettings()','retest','title="管理网站"')}${!d.on&&active?'<small>仅测程序内线路</small>':''}</div><div class="flex">${pager}${btn(artIcon('refresh',15)+(w.running?'检测中':'重新检测'),"send('testSites')",'retest',w.running||!active||!selected.length||d.busy?'disabled':'')}</div></div>${count?`<div class="grid siteRail" data-pages="${count}" style="--site-page:${sitePage}" onwheel="wheelSites(event,this)" onpointerdown="dragSites(event,this)" ondragstart="return false">${sheets}</div>`:btn('选择常用网站','siteSettings()','change')}</section>`)
}
function showSitePage(i){
 const grid=document.querySelector('.services .siteRail')
 if(!grid||i<0||i>=Number(grid.dataset.pages)||sitePage===i)return
 sitePage=i
 const section=grid.closest('.services')
 const tmp=document.createElement('div')
 tmp.innerHTML=claySites()
 sync(section,tmp.querySelector('.services'))
}
function slideSites(n){showSitePage(sitePage+n)}
let siteWheelAt=0
function wheelSites(e,grid){
 if(e.ctrlKey||e.metaKey||Number(grid.dataset.pages)<2)return
 const delta=Math.abs(e.deltaX)>Math.abs(e.deltaY)?e.deltaX:e.deltaY
 if(!delta)return
 const next=sitePage+Math.sign(delta)
 if(next<0||next>=Number(grid.dataset.pages))return
 e.preventDefault()
 const now=Date.now()
 if(now-siteWheelAt<310)return
 siteWheelAt=now
 showSitePage(next)
}
function dragSites(e,grid){
 if(!e.isPrimary||e.button!==0||Number(grid.dataset.pages)<2)return
 const start=e.clientX,id=e.pointerId
 let moved=false
 function move(ev){
  if(ev.pointerId!==id)return
  const dx=ev.clientX-start
  if(!moved&&Math.abs(dx)<7)return
  if(!grid.isConnected)return end(ev)
  if(!moved){grid.setPointerCapture(id);moved=true}
  const edge=dx>0?sitePage===0:sitePage===Number(grid.dataset.pages)-1
  grid.style.setProperty('--site-offset',Math.max(-grid.clientWidth,Math.min(grid.clientWidth,dx))*(edge ? .14 : 1)+'px')
 }
 function end(ev){
  if(ev.pointerId!==id||ev.type==='lostpointercapture'&&ev.target!==grid)return
  window.removeEventListener('pointermove',move)
  window.removeEventListener('pointerup',end)
  window.removeEventListener('pointercancel',end)
  grid.removeEventListener('lostpointercapture',end)
  grid.style.removeProperty('--site-offset')
  if(!moved||ev.type!=='pointerup')return
  const dx=ev.clientX-start
  if(Math.abs(dx)>38)slideSites(dx>0?-1:1)
 }
 window.addEventListener('pointermove',move)
 window.addEventListener('pointerup',end)
 window.addEventListener('pointercancel',end)
 grid.addEventListener('lostpointercapture',end)
}
function clayNodeCard(x){
 return `<b class="node-card-name">${short(x)}</b>
 <span class="node-card-origin">${sourceChip(x.sourceIndex)||nodeChip(sourceLabel(x))}</span>
 ${nodeReadings(x)}
 <span class="node-card-meta node-chips">${nodeTags(x)}</span>
 ${quality(x,true)}`
}
function clayHome(hero,parts){
 if(!d.sources.length)return hero
 const layout=(d.ui?.Layout??'route sites mode health').split(' ').filter(k=>Object.hasOwn(parts,k))
 const standard=['sites mode health','route sites mode health','route sites mode health traffic'].includes(layout.join(' '))
 let html=hero
 const chart=layout.includes('traffic')?traffic51():''
 if(standard){
  html+=controlStrip()+(layout.includes('route')?parts.route():'')+claySites()+chart+frequent51()+clayWrap('<div class="row under exit-only">'+mainBadge()+'</div>')
 }
 for(let i=0;!standard&&i<layout.length;i++){
  const k=layout[i]
  if(k==='sites'){html+=claySites();continue}
  if(k==='traffic'){html+=chart;continue}
  if(k==='health'||k==='mode'){
   const other=k==='health'?'mode':'health',both=layout[i+1]===other
   html+=clayWrap(`<div class="row under${k==='health'&&!both?' exit-only':''}">${(both?[k,other]:[k]).map(x=>x==='health'?mainBadge():clayModes()).join('')}</div>`)
   if(both)i++
  }else html+=parts[k]()
 }
 return html+clayWrap((d.smartDns?`<div class="between"><span>智能 DNS · ${d.smartDns.plan.Enabled?esc(d.smartDns.status):'未开启'}</span>${btn('DNS 优选','resolverPanel()','link')}</div>`:'')+runtimeSummary())
}

function runtimeSummary(){
 const r=d.runtime||{}
 return `<button class="runtimeLine" onclick="runtimeDetails()" aria-label="运行详情">
  <span>${ico('windows',15)}${esc(r.os||'Windows')}</span>
  <span>逻辑处理器 <b>${esc(r.cpus||'—')}</b></span>
  <span>WebView2 <b>${esc(r.web||'—')}</b></span>
 <span>HiProx ${appVersion} ${ico('right',15)}</span></button>`
}
function coreLabel(version){
 return version?.startsWith('HiProx-Core-')?'HiProx Core '+version.split('+')[0].slice(12):'HiProx Core'
}
const runtimeCoreLabel=()=>coreLabel(d.runtime?.core)
const runtimeStatus=()=>d.dead?'未运行':'运行中'
const runtimeAddress=()=>!d.dead&&Number.isInteger(d.port)&&d.port>0&&d.port<=65535?'127.0.0.1:'+d.port:''

function runtimeReadings(){
 const r=d.runtime||{},version=r.core||''
 const upstream=version.match(/\+Mihomo-([^+]+)/)?.[1]||
  version.match(/^(?:Mihomo[- ])?(v?\d+\.\d+\.\d+(?:[-+][\w.-]+)?)$/)?.[1]
 const rows=[['应用','HiProx '+appVersion],['内核',runtimeCoreLabel()],['内核状态',runtimeStatus(),true],
  ['上游项目','Mihomo · MetaCubeX'],['上游版本',upstream||'—'],
  ['混合代理端口',runtimeAddress()||'—'],['系统',r.build?r.os+' · Build '+r.build:r.os||'Windows'],
  ['逻辑处理器',r.cpus||'—'],['WebView2',r.web||'—'],['运行权限',d.elevated?'管理员':'普通用户',true]]
 return rows.map(([k,v,localize])=>`<div><dt>${k}</dt><dd${localize?' class="runtime-copy"':''}>${esc(v)}</dd></div>`).join('')
}
function runtimeDetails(){
 panel('运行详情',`<dl id="runtime-rows" class="runtimeRows">${runtimeReadings()}</dl><div class="dialog-actions">${btn('查看诊断',"hide();go('diagnostics')",'solid')}</div>`,'runtime')
}
