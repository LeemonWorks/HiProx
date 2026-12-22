icons.health='M2 12h5l3-9 4 18 3-9h5'
let expandedHistory=false
function summary(){
 let h=d.health,a=h.results.find(x=>x.Host==='claude.ai'),b=h.results.find(x=>x.Host==='api.anthropic.com')
 const stale=h.age>Math.max(60,h.interval*2+20)
 let message=h.running?'检测中…':!h.interval?'自动检测已关闭':!d.on?'等待开启系统代理或 TUN':!h.valid?'等待首次检测':stale?'结果已过期':h.unstable?'连续异常 · 查看诊断':!a?.Ip||!b?.Ip?'出口待确认':Math.min(h.webSamples,h.apiSamples)>=2?'出口稳定 · 连续 '+Math.min(h.webSamples,h.apiSamples)+' 次一致':'正在确认稳定性'
 return btn(`<span>${ico('health',19)} 服务出口</span><span>${esc(message)}</span><span>今日变化 ${h.webChanges+h.apiChanges+(h.refChanges||0)} 次 ${ico('right',15)}</span>`,"go('diagnostics')", 'healthbar'+(h.unstable||h.valid&&(!a?.Ip||!b?.Ip||stale)?' unconfirmed':''))
}
function configureHealth(){
 let h=d.health
 panel('服务出口监测',`<p>仅在本程序开启系统代理或 TUN 期间，定期通过当前分流线路请求 claude.ai 与 api.anthropic.com 的公开诊断路径。无需登录，不发送账号凭据。</p><label for="period">每轮结束后的等待时间</label><select id="period">${[0,15,30,60,120].map(n=>`<option value="${n}" ${h.interval===n?'selected':''}>${n?n+' 秒':'关闭自动检测'}</option>`).join('')}</select>${check("reference","同时通过 Cloudflare 查询同线路参考出口",h.reference)}<small>同线路参考出口单独显示，目标网站实际看到的 IP 可能不同。</small><p>普通变化只记入历史，不自动换线。开启提醒后，同一检测点连续 3 次变化或中断才提醒，持续异常仅提醒一次，恢复后再次异常仍间隔至少 15 分钟。每个域名最多保留 ${d.ui?.History||60} 条变更，使用 Windows 账户加密保存在本机。</p>${btn('保存',`send('monitor',{seconds:+$('period').value,reference:$('reference').checked});hide()`,'solid block')}`)
}
function clearHistory(){
 confirmPanel('清空出口历史','<p>将永久删除各节点的出口历史、检测域名的出口记录和今日变化计数，并重置主线路出口观测。自动检测设置将保留。</p>','确认清空',ok=>{if(ok)send('clearHistory')})
}
function captureLabel(){
 return d.tun&&d.system?'TUN 与系统代理已开启':d.tun?'TUN 已开启':d.system?'系统代理已开启':'未接管系统流量'
}
function modeBar(){
 return `<section class="modes"><div><b>路由模式</b>${modeTabs()}<small>${d.direct?'直连模式 · 分流暂停':d.global?'公网流量走主线路 · 服务分流暂停':'按规则分流 · 国内默认直连'}</small></div><div>${btn('自定义规则',`go('rules')`,'link')}${btn('TUN 虚拟网卡　'+(d.tun?'已开启':'已关闭'),'tunDialog()',d.tun?'solid':'outline',d.dead&&!d.tun?'disabled':'')}${btn('区别说明','modeHelp()','link')}</div></section>`
}
function modeHelp(){
 panel('全局与 TUN 的区别',`<h3>路由模式决定流量去哪里</h3><p>直连模式让已接管请求直接访问目标，可能暴露本机出口。规则模式按地区与服务分流。全局模式让已接管的公网流量走主线路，本机与常用局域网地址仍直连。切回规则后恢复原有分流。</p><h3>接管方式决定谁使用代理</h3><p>系统代理只影响遵循系统设置的应用。部分 UDP、游戏和命令行工具可能绕过它。TUN 创建虚拟网卡，接管更多 TCP 和 UDP。两者可以单独开启或同时开启。</p><p>全局不等于 TUN。节点需支持 UDP，启用 TUN 也不保证所有应用都走代理。可在诊断页对比 WebRTC 出口。</p>${btn('知道了','hide()','solid block')}`)
}
function changeMode(enable){
 if(!d.direct&&!!d.global===enable)return
 if(page==="rules"&&ruleDirty)return toast("请先保存或撤销规则修改，再切换模式","warning")
 panel(enable?'切换到全局模式？':'切回规则模式？',`<p>${enable?'已接管的公网流量将统一使用主线路。独立服务分流暂停，出口 IP 可能变化。':'恢复国内默认直连与原先的服务分流，各服务的出口可能改变。'}</p><p>切换会重载内核，已有连接可能需要重连。${d.tun?'TUN 会短暂断开，期间网络可能直连。':''}</p>${btn('确认切换',`hide();send('global',{enable:${enable}})`,'solid block')}${btn('取消','hide()','outline block')}`)
}
function tunDialog(){
 const first=!d.tun&&!d.elevated&&d.tunService!=='运行中'
 panel(d.tun?'关闭 TUN 虚拟网卡？':'开启 TUN 虚拟网卡',`<p>${d.tun?(d.system?'系统代理会继续运行。未遵循系统代理的程序可能改为直连。':'系统代理未开启，关闭 TUN 后应用可能直连。'):'创建 HiProx TUN 虚拟网卡并设置自动路由、严格路由和 DNS 接管。可能与其他 VPN、局域网或企业网络冲突。'}</p>${!d.tun&&!d.elevated?'<div class="hint">首次安装或更新网络服务需要 Windows 授权。服务随系统启动，只有开启 TUN 时才接管网络。可在诊断页卸载。按进程名分流需使用管理员模式。</div>':''}<p>只在本次运行生效，关闭窗口会保留托盘运行。退出程序会停止 TUN。节点本身需要支持 UDP。</p>${btn(d.tun?'确认关闭':first?'授权安装并开启':'确认开启',`hide();send('tun',{enable:${!d.tun}})`,'solid block')}${btn('取消','hide()','outline block')}`)
}
let iceBusy=false,iceError='',waitingUdp=false
async function runIce(direct=false){
 if(iceBusy||d.busy)return
 const path=d.pathKey
 iceBusy=true;iceError='';render()
 let pc,timer
 const addresses=new Set()
 try{
  pc=new RTCPeerConnection({iceServers:[{urls:'stun:stun.l.google.com:19302'},{urls:'stun:stun.cloudflare.com:3478'}]})
  pc.createDataChannel('check')
  await new Promise((resolve,reject)=>{
   timer=setTimeout(resolve,7500)
   pc.onicecandidate=({candidate:c})=>{
    if(!c)return resolve()
    if(c.type==='srflx'&&c.protocol==='udp'&&c.address)addresses.add(c.address)
   }
   pc.createOffer().then(offer=>pc.setLocalDescription(offer)).catch(reject)
  })
  if(d.pathKey!==path||d.busy)iceError='线路或设置已变化，请重测。'
  else{waitingUdp=true;send('udp',{addresses:[...addresses],path,direct})}
 }catch{iceError='内置 WebView 无法完成 WebRTC 检测。'}
 finally{clearTimeout(timer);pc?.close();iceBusy=false;if(page==='diagnostics')render()}
}
function detailedIce(){
 panel('本次使用直连对照？',`<p>这次会额外向 ipify 发出不走系统代理的 HTTPS 请求，查询直连公网 IP。对方能看到本次请求的来源 IP。结果只在本次诊断中显示。</p><p>其他 VPN、企业网关或路由器仍可能影响结果。本程序不会关闭 TUN 或修改路由。</p>${btn('同意并检测一次','hide();runIce(true)','solid block')}${btn('取消','hide()','outline block')}`)
}
function udpPanel(){
 let u=d.udp?.key===d.pathKey?d.udp:null
 let message=waitingUdp?'正在查询 HTTPS 对照出口…':iceBusy?'正在收集公网 UDP 地址…':iceError||(!u?'对比 WebRTC 的 UDP 出口和主线路 HTTPS 出口。':'未取得有效 UDP 公网地址，无法判断。')
 const row=(label,ip)=>`<div class="iprow"><span>${label}</span><b>${esc(ip||'未取得')}</b><small>归属地　${esc(u?.places[ip]||'未知')}</small></div>`
 let report=waitingUdp||iceBusy||iceError||!u?.comparisons.length?`<p class="note">${esc(message)}</p>`:u.comparisons.map(g=>{
  const risk=udpRisk(g.addresses,g.reference,d.on,g.direct)
  return `<div class="udpgroup"><h3>${esc(g.family)}</h3><div class="verdict ${risk.tone}"><b>${risk.label}</b><span>${esc(risk.reason)}</span></div>${g.addresses.map(ip=>row('UDP 出口',ip)).join('')}${row('代理 HTTPS',g.reference)}${u.direct?row('直连对照',g.direct):''}${u.direct&&!g.direct?'<small>直连对照失败，仅比较代理与 UDP 出口。</small>':''}</div>`
 }).join('')
 const unavailable=d.tun||!d.system
 return `<section class="panel udpbox"><div class="between"><h2>WebRTC UDP 泄露检测</h2><div class="row">${btn('常规检测','runIce()','outline',iceBusy||d.busy||d.dead?'disabled':'')}${btn('三方对照','detailedIce()','solid',unavailable||iceBusy||d.busy||d.dead?'disabled':'')}</div></div>
 ${report}<p class="note">${u&&!waitingUdp&&!iceBusy&&!iceError?'检测时间 '+esc(u.time)+' · ':''}检测使用 Google 和 Cloudflare STUN 及 ipify。UDP 可能绕过代理。归属地由本地 IP 库提供，结果仅代表内置 WebView。${unavailable?'三方对照仅支持已开启系统代理且未开启本程序 TUN 的情况。':'直连请求仅在单次确认后发送。'}</p>
 ${btn('如何判断直连 IP 暴露？','udpHelp()','link')}</section>`
}
function udpHelp(){
 panel('UDP 出口判断依据',`<p>WebRTC 通过 STUN 取得公网 UDP 地址，再和主线路 HTTPS 地址比较。独立分流的服务可能使用其他出口。</p><h3>三方对照</h3><p>IPv4、IPv6 分开判断。同族 UDP 命中直连对照地址且与代理不同，标为「检测到直连 IP 暴露」。直连和代理相同则无法区分。三者不同只能说明出口异常。</p><h3>可能泄露</h3><p>至少一个同地址族的 UDP 出口与 HTTPS 不同。可能是应用直连，也可能是分流、多出口或运营商 NAT。单看归属地无法证实泄露。</p><h3>本次一致</h3><p>本次可比较的地址相同。不能据此保证其他浏览器或应用的出口一致。</p><h3>无法判断</h3><p>未接管流量、缺少地址、仅有 IPv4 和 IPv6 跨族结果时，无法确认。没有 UDP 候选也可能是网络限制或节点不支持 UDP。</p><p>如结果不同，先确认当前模式与节点的 UDP 支持，再按需开启 TUN 复测。仅切换全局不会自动接管 UDP。</p>${btn('知道了','hide()','solid block')}`)
}
function exitState(h,r,count){
 if(h.running)return ['checking','检测中']
 if(!r)return ['muted','尚未检测']
 if(h.age>Math.max(60,h.interval*2+20))return ['muted','结果已过期']
 if(!r.Ip)return [['超时','连接失败','服务端错误'].includes(r.State)?'failed':'uncertain',r.State||'未返回出口']
 return count>=2?['stable','连续相同']:['observed','已观测']
}
function speedDiagnostics(main){
 const tests=[
  ['入口','TCP 入口',main?.tcpSupported===false?'当前协议或模式不适用':positive(main?.tcp)?`${main.tcp} ms · ${elapsed(main.tcpAge)}`:'尚未检测','tcp'],
  ['代理','手测代理延迟',positive(measuredMs(main))?`${measuredMs(main)} ms · ${elapsed(main.bench.age)}`:'尚未检测','standard'],
  ['下载','实测正文速度',main?downloadValue(main):'尚未检测','download']
 ]
 const q=d.speed?.queue
 const active=d.speedBusy&&lines.some(x=>x.speedTest)
 return `<section class="panel networkHealth"><div class="between"><h2>主线路分项测速</h2>${main?btn('节点详情',`details('${main.id}')`,'link'):''}</div>
  <div class="networkHealthGrid">${tests.map(([title,label,value,mode])=>`<section><h3>${title}</h3><small>${label}</small><b>${esc(value)}</b>
   ${mode==='download'?`<small>首块 ${positive(main?.downloadFirst)?main.downloadFirst+' ms':'—'} · 最近 ${elapsed(main?.bench?.lastAge??main?.speedAge)}${d.speed?' · 正文上限 '+d.speed.budgetMiB+' MiB':''}</small>`:''}
   ${btn('检测'+title,`diagnoseSpeed('${mode}')`,'outline',benchmarkAllowed(main,mode)?'':'disabled')}</section>`).join('')}</div>
  ${q?.running?btn('取消队列','cancelSpeedQueue()','outline',q.cancelling?'disabled':''):active?btn('取消测速','cancelActiveBenchmark()','outline',pendingBenchmark?'disabled':''):''}
  ${speedProgressBar()}<p class="note" role="status">${[speedProgress(),esc(main?.speedError)].filter(Boolean).join(' · ')}</p></section>`
}
function diagnoseSpeed(mode){
 const main=node(d.active)
 if(!benchmarkAllowed(main,mode))return
 details(main.id)
 runBenchmark(mode)
}
function diagnostics(){
 const h=d.health,find=host=>h.results.find(x=>x.Host===host)
 const line=node(d.webLine||d.aiLine||d.active)
 const main=node(d.active),exit=d.mainExit||{}
 const hasExit=!d.dead&&d.on&&exit.ip
 const exitStale=exit.age>Math.max(90,(exit.period||0)*2+15)
 const exitStatus=d.dead?'内核未运行':!d.on?'未接管':exit.running?'检测中':exitStale?'上次结果已过期':exit.state||'尚未检测'
 const web=find('claude.ai'),api=find('api.anthropic.com')
 const stale=h.age>Math.max(60,h.interval*2+20)
 const compared=h.running?'正在检测网页和 API 出口':stale?'上次结果已过期，请重新检测':!web?.Ip||!api?.Ip?'出口信息不完整，暂不能确认是否一致':web.Ip===api.Ip?'本次网页和 API 出口相同':'本次网页和 API 出口不同，请核对分流'
 const one=(host,label,total,route,span,count)=>{
  const r=find(host),[tone,status]=exitState(h,r,count)
  const last=h.history.find(x=>x.host===host&&x.kind==='出口变化')
   return `<section class="panel ipbox ${tone}"><div class="between"><h3>${label}</h3><b class="exitbadge">${esc(status)}</b></div>
  <div class="last">${host} · ${esc(route||'等待线路')}</div>
  <div class="ipvalue">${r?.Ip?(h.running||stale?'上次 ':'')+esc(r.Ip):'出口未知'}</div>
  <div class="between"><span>${esc(r?.Region||'地区未知')}${r?.Ms?' · '+r.Ms+' ms':''}</span><b class="${total?'attention':''}">今日变化 ${total} 次</b></div>
  <div class="last">${esc(span||'暂无连续观测')}</div>
  ${total&&last?`<div class="last attention">最近变化 · ${esc(last.time)}<br>${last.previous?esc(last.previous)+' → ':''}${esc(last.ip)}</div>`:''}</section>`
 }
 const history=h.history.slice(0,expandedHistory?180:5)
 return `<h1 hidden>网络诊断</h1><div class="bandR between"><div><h2>${d.dead?'等待内核启动':d.on?'已连接 · '+captureLabel():'尚未接管流量'}</h2><small>${main?short(main):'等待主线路'}</small></div>${btn('一键诊断','auditConfirm()','outline',d.busy?'disabled':'')}</div>
 <div class="splitR diagnosticsR"><section class="panel"><span class="emblemR">${ico("globe",19)}</span><b>出口 IP</b><h2>${hasExit?esc(exit.ip):esc(exitStatus)}</h2><small>${hasExit?'上次检测 · '+esc(elapsed(exit.age)):esc(exitStatus)}</small>${btn('检测出口',"send('mainExit')",'link',!d.on||d.dead||d.paused||!main||d.busy||exit.running?'disabled':'')}</section>
 <section class="panel"><span class="emblemR">${ico("swap",19)}</span><b>WebRTC UDP</b><h2>${iceBusy?'检测中':d.udp&&d.udp.key===d.pathKey?'已检测 · 查看对照结果':'尚未检测'}</h2><small>对照浏览器 UDP 与代理出口</small>${btn('查看对照','document.getElementById(\'udpR\').scrollIntoView()','link')}</section>
 <section class="panel"><span class="emblemR">${ico("refresh",19)}</span><b>智能 DNS</b><h2>${d.smartDns?esc(resolverStatus(d.smartDns)):'尚未启用'}</h2><small>${esc(d.smartDns?.status||'仅调整客户端内部解析')}</small>${d.smartDns?btn('检测详情','resolverPanel()','link'):''}</section>
 <section class="panel"><span class="emblemR">${ico("routes",19)}</span><b>代理端口</b><h2>${!d.dead&&d.port?'127.0.0.1:'+esc(d.port):'未启动'}</h2><small>${captureLabel()} · ${d.tun?'TUN 已开启':'TUN 已关闭'}</small>${btn('代理与端口',"go('settings');setPrefTab(1)",'link')}</section></div>
 ${typeof claySites==='function'?claySites():''}${speedDiagnostics(main)}${auditSection()}
 <section class="panel networkHealth"><h2>网络健康</h2><div class="networkHealthGrid">
 <section><h3>流量接管</h3><b>${captureLabel()}</b><small>${d.dead?'内核未运行':d.paused?'主线已暂停':'内核运行中'}${main?' · '+short(main):''}</small></section>
 <section><h3>主线路出口</h3><b>${hasExit?(exit.running||exitStale?'上次 ':'')+esc(exit.ip):esc(exitStatus)}</b>
 ${hasExit?`<small>${esc([exit.region,exit.running||exitStale?exitStatus:exit.age>=0?age(exit):''].filter(Boolean).join(' · '))}</small>`:''}
 ${btn(exit.running?'检测中':'检测主线路出口',"send('mainExit')",'outline',!d.on||d.dead||d.paused||!main||d.busy||exit.running?'disabled':'')}</section>
 <section><h3>系统 DNS</h3><b>${esc(h.dns||'尚未检测')}</b>${btn('解析 claude.ai',"send('dns')",'outline',d.busy?'disabled':'')}<small>仅检查域名解析，无法判断 DNS 泄露。</small></section>
 </div></section>
 ${websites()}
 <div id="udpR">${udpPanel()}</div>
 <section class="claudeDiagnostics">
 <div class="between"><h2>服务出口监测</h2><div class="row">${btn(ico('clock')+(h.interval?'自动检测 · '+h.interval+' 秒':'自动检测设置'),'configureHealth()','link')}${btn(ico('refresh')+(h.running?'正在检测':'检测出口和服务'),"send('diagnose')",'outline',h.running||d.dead||!line||d.busy?'disabled':'')}</div></div>
 <div class="between note"><span>${compared}</span><small>${!d.on?'仅测试程序内线路':captureLabel()}${h.checkedAt?' · 采样于 '+esc(h.checkedAt):''}</small></div>
 <div class="ipgrid">${one('claude.ai','Claude 网页',h.webChanges,h.webRoute,h.webSpan,h.webSamples)}${one('api.anthropic.com','Claude API',h.apiChanges,h.apiRoute,h.apiSpan,h.apiSamples)}</div>
 ${h.reference?`<div class="between refcheck"><b>网页线路参考 · Cloudflare</b><span>${esc(find("www.cloudflare.com")?.Ip||find("www.cloudflare.com")?.State||(["拦截","直连"].includes(h.webRoute)?"当前路由不查询参考出口":"待测"))}</span><small>今日变化 ${h.refChanges} 次 · 仅代表该参考站点</small></div>`:''}
 <p class="note">只显示诊断请求返回的出口，无法确认登录会话的实际 IP。变化仅提醒，不换线。网站、DNS 和 WebRTC 单独检测。</p>
 </section>
 <section class="panel"><div class="between"><h2>服务诊断</h2><small>${esc(h.fullAt||'等待「检测出口和服务」')}</small></div>
 ${[['status.claude.com','Claude 服务状态'],['chatgpt.com','ChatGPT 出口']].map(([host,name])=>{let r=find(host);return `<div class="between testrow"><span>${name}</span><small>${esc(r?.Ip||r?.State||'未检测')}${r?.Ms?' · '+r.Ms+' ms':''}</small></div>`}).join('')}
 </section>
 <section class="panel healthlog"><div class="between"><h2>出口历史</h2>${btn('清空历史','clearHistory()','link danger')}</div>
 ${history.map(x=>`<div class="event"><small>${esc(x.time)}</small><span>${x.host==='claude.ai'?'网页':x.host==='www.cloudflare.com'?'参考':'API'} · ${esc(x.kind)}</span><b>${x.previous&&x.previous!==x.ip?esc(x.previous)+' → ':''}${esc(x.ip)} ${esc(x.region)}</b><small>${x.previousRoute&&x.previousRoute!==x.route?esc(x.previousRoute)+' → ':''}${esc(x.route)}</small></div>`).join('')||'<p class="note">首次观测、出口或线路变化时会在这里记录。</p>'}
 ${h.history.length>5?btn(expandedHistory?'收起':'查看全部','expandedHistory=!expandedHistory;render()','link'):''}</section>`
}
