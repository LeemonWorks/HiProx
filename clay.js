const clayWrap=html=>`<div class="clayScope"><div class="c">${html}</div></div>`
const clayButton=(title,svg,fn)=>btn(svg==='search'?ico('search',19):artIcon(svg,19),fn,'round',`title="${esc(title)}" aria-label="${esc(title)}"`)
let clayPage
function header(){
 if(page!==clayPage){document.body.scrollTop=0;clayPage=page}
 const active=({vault:'settings',tools:'diagnostics',events:'diagnostics'})[page]||page
 const actions=clayButton('搜索 Ctrl + '+(d.ui?.Shortcut||'k').toUpperCase(),'search','palette()')+(page==='home'&&d.sources?.length?clayButton('编辑首页','layers','customize()'):'')+clayButton('运行记录','clock','logs()')+clayButton('设置','gear',"go('settings')")+clayButton('退出程序','power','exitPanel()')
 const dock=menu.filter(([p])=>p!=='settings').map(([p,t,k])=>btn(ico(k,19)+`<span>${t}</span>`,`go('${p}')`,active===p?'active':'',`title="${t}" aria-label="${t}" ${active===p?'aria-current="page"':''}`)).join('')
 $('hdr').innerHTML=`<div class="c"><div class="row mast"><div class="brand flex">${artLogo}HiProx</div><div class="tools flex">${actions}</div></div><div class="dock"><nav aria-label="主导航">${dock}</nav></div></div>`
}
const mainExitLabels={
 Baseline:'首次观测',Same:'本次与上次相同',AddressChanged:'同节点 IP 变化',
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
 return btn(`<span class="world">${artIcon('globe',21)}</span><span class="addr">主线路出口 IP<strong>${esc(ip||'—')}</strong></span><span class="ok ${tone}">${esc(label)}</span>${artIcon('arrow',16)}`,'exitDialog()','exit',`title="${esc(ip||'主线路出口')} · ${esc(label)}"`)
}
function clayModes(){
 return `<div class="modes flex" title="${d.global?'全局 · 服务分流暂停':'路由模式'}"><div class="seg flex">${['规则','全局'].map((n,i)=>btn(n,`changeMode(${!!i})`,!!d.global===!!i?'picked':'',`aria-pressed="${!!d.global===!!i}"`)).join('')}</div>${btn(`TUN<i class="toggle ${d.tun?'yes':''}"></i>`,'tunDialog()','tun',`aria-pressed="${!!d.tun}" title="TUN ${d.tun?'已开启':'已关闭'}" ${d.dead&&!d.tun?'disabled':''}`)}${btn(ico('rules',17),"go('rules')",'glyph','title="自定义规则" aria-label="自定义规则"')}${btn(artIcon('dots',19),'modeHelp()','glyph','title="区别说明" aria-label="区别说明"')}</div>`
}
const dialMarks='<div class="marks" aria-hidden="true">'+Array.from({length:72},(_,i)=>`<i style="transform:rotate(${i*5}deg)"></i>`).join('')+'</div>'
function clayRateTrend(){
 const samples=rates.slice(-24)
 if(!d.on||d.dead||!d.down||!d.up||d.down==='—'||d.up==='—'||samples.length<2)return ''
 const values=samples.flat()
 if(!values.every(v=>Number.isFinite(v)&&v>=0))return ''
 const peak=Math.max(1,...values)
 const lines=[0,1].map(i=>`<polyline points="${samples.map((pair,j)=>`${2+92*j/(samples.length-1)},${18-16*pair[i]/peak}`).join(' ')}"/>`).join('')
 return `<svg class="rateTrend" role="img" viewBox="0 0 96 20"><title>最近 ${samples.length} 次流量采样：实线下载，虚线上传</title>${lines}</svg>`
}
function clayHero(a,fresh,status,tip){
 if(fresh)return clayWrap(`<section class="panel homeSetup"><h1>开始使用 HiProx</h1>
  <ol>
   <li><b>添加来源</b><p>支持订阅链接、本地 YAML 和单个节点。</p></li>
   <li><b>等待线路验证</b><p>导入后会自动探测候选线路，可在线路页查看结果。</p></li>
   <li><b>开启流量接管</b><p>线路就绪后，在首页手动开启系统代理，或按需开启 TUN。</p></li>
  </ol>${btn('添加订阅或节点','addSource()','change',d.busy?'disabled':'')}</section>`)
 const rate=(v,label,k)=>{const [n,u]=String(v||'—').split(' ');return `<div><small>${artIcon(k,15)}${label}</small><strong>${esc(n)}</strong> <em>${esc(u)}</em></div>`}
 const time=[Math.floor(d.seconds/3600),Math.floor(d.seconds/60)%60,d.seconds%60].map(n=>String(n||0).padStart(2,'0')).join(':')
 const power=d.system?'关闭系统代理':d.tun?'管理 TUN · 开启系统代理请前往设置':'开启系统代理'
 const state=d.tun&&!d.system&&!a?.fail?'TUN 已开启':status
 const disabled=!d.system&&!d.tun&&!usable(a)
 const strat=d.paused?'主线已暂停':d.pinned?'手动固定':strategyModeLabel(d.strategy?.Mode)
 const routeName=d.dead?'内核未就绪':!a?'正在寻找线路':short(a)
 const title=a?esc(a.name+' · '+sourceLabel(a)+' · '+age(a)):esc(tip)
 return `<div class="clayScope"><div class="c ${d.on?'':'off'} ${d.busy||d.changing?'wait':''}">
  <div class="tiles"><section class="onoff"><div class="row"><div title="${esc(tip)}"><div class="state flex"><i></i>${state}</div><time>${d.on?time:'— : — : —'}</time></div><div class="louvers"></div></div>
  <div class="dial">${dialMarks}${btn(artIcon('power',44),d.tun&&!d.system?'tunDialog()':"send('power')",'power',`title="${power}" aria-label="${power}" aria-pressed="${!!d.system}" ${disabled||d.busy?'disabled':''}`)}</div>
   ${btn('<small>全局实时流量</small>'+rate(d.dead?'—':d.down,'下载','down')+rate(d.dead?'—':d.up,'上传','up')+clayRateTrend(),"go('connections')",'rates flex','title="活动连接"')}</section>
 <section class="clay"><div class="route"><div class="row"><small>${d.failover?'备用驻留 · '+esc(d.failover.at)+' · 原线路连续失败 '+d.failover.rounds+' 轮':'当前线路'}</small>${btn(artIcon('gear',15)+strat,'strategyDialog()','badge',`title="${esc(policyLabel())}"`)}</div>
  ${btn((a?marker(a.region):'')+`<strong>${routeName}</strong>`+artIcon('arrow',18),a?`details('${a.id}')`:"go('lines')",'name',`title="${title}"`)}
   <div class="flex sub">${a?sourceChip(a.sourceIndex):'请检查订阅与运行记录'}</div>
   ${a?nodeReadings(a):''}
   ${d.failover&&node(d.failover.from)?btn(node(d.failover.from).ready?'原线路已恢复 · 查看并手动回切':'原线路待复核 · 查看详情',`details('${d.failover.from}')`,'link'):''}</div>
  <div class="flex mainActions">${btn(artIcon('swap',17)+'更换线路',"go('lines')",'change')+btn(artIcon('route',18),'routing()','glyph','title="服务分流" aria-label="服务分流"')}</div>${planet()}</section></div></div></div>`
}
function claySites(){
 const w=d.websites
 if(!w)return ''
 const selected=w.sites.filter(x=>x.selected),active=w.ready??(d.active&&!d.dead)
 const cards=selected.map(s=>{
   const {stamp,...reading}=siteReading(s)
   const {state,tone,speed}=active?reading:{state:'待连接',tone:'idle',speed:''},ok=['good','redirect'].includes(tone)
   const pending=active&&s.pending
  const text=ok&&speed?(tone==='redirect'?'↗ ':'')+speed:state
  const ms=s.result?.Ms||0
  const rank=ms>(d.ui?.Slow||1800)?'bad':ms>(d.ui?.Good||900)?'amber':ms>(d.ui?.Fast||300)?'normal':''
   const status=pending?'testing':ok?rank:tone==='bad'?'bad':tone==='warn'?'amber':'idle'
   return btn(`<span class="mark">${siteIcon(s)}</span><span class="serviceName">${esc(s.name)}</span><b class="${status}">${esc(text)}</b>${siteLastCheck(stamp)}`,'siteDetail(this.dataset.host)','service',`data-host="${esc(s.host)}" title="${esc(s.host)} · ${esc(state)}"`)
 }).join('')
 const extra=selected.length>6
 return clayWrap(`<section class="services"><div class="row"><div class="flex"><h2>常用服务</h2>${btn(artIcon('gear',15)+(w.interval?w.interval+' 秒':'手动'),'siteSettings()','retest','title="管理网站"')}${!d.on&&active?'<small>仅测程序内线路</small>':''}</div><div class="flex">${extra?btn(artIcon('arrow',15),'slideSites(-1)','glyph prev','aria-label="上一组"')+btn(artIcon('arrow',15),'slideSites(1)','glyph','aria-label="下一组"'):''}${btn(artIcon('refresh',15)+(w.running?'检测中':'重新检测'),"send('testSites')",'retest',w.running||!active||!selected.length||d.busy?'disabled':'')}</div></div>${cards?`<div class="grid">${cards}</div>`:btn('选择常用网站','siteSettings()','change')}</section>`)
}
function slideSites(n){const grid=document.querySelector('.clayScope .grid');grid.scrollBy({left:n*(grid.clientWidth+15),behavior:'smooth'})}
function clayNodeCard(x){
 return `<b class="node-card-name">${short(x)}</b>
 <span class="node-card-origin">${sourceChip(x.sourceIndex)||nodeChip(sourceLabel(x))}</span>
 ${nodeReadings(x)}
 <span class="node-card-meta node-chips">${nodeTags(x)}</span>
 ${quality(x,true)}`
}
function clayHome(hero,parts){
 if(!d.sources.length)return hero
 const layout=(d.ui?.Layout??'sites mode health').split(' ').filter(k=>Object.hasOwn(parts,k))
 let html=hero
 for(let i=0;i<layout.length;i++){
  const k=layout[i]
  if(k==='sites'){html+=claySites();continue}
  if(k==='health'||k==='mode'){
   const other=k==='health'?'mode':'health',both=layout[i+1]===other
   html+=clayWrap(`<div class="row under">${(both?[k,other]:[k]).map(x=>x==='health'?mainBadge():clayModes()).join('')}</div>`)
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
