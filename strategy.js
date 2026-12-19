(()=>{
 const modes={
  stable:['稳定优先','连续失败后复核备用，不因延迟升高切换。','连续失败达到阈值后复测备用，通过才切换。原主线恢复后不自动切回。'],
  manual:['固定使用','仅手动切换，主线故障时保持等待。','保留已选主线。没有已选线路时可自动初选。'],
   performance:['综合优选','综合分持续领先 8 分并通过复核。','综合分持续领先至少 8 分且复核通过才切换。故障恢复不自动回切。'],
   speed:['速度优先','下载速度持续领先 25% 且快 0.1 MB/s 以上。','有效下载速度持续领先至少 25% 且快 0.1 MB/s 以上，复核通过才切换。不自动开启下载测速，故障恢复不回切。'],
   latency:['延迟优先','延迟持续降低 20% 且快 20 ms 以上。','后台延迟持续降低至少 20% 且快 20 ms 以上，复核通过才切换。故障恢复不自动回切。']
 }
 const failureField=['FailoverFailures','触发故障切换的连续失败次数',1,10,3]
 const fields=[
  ['MainTimeoutSeconds','主线路及复核超时（秒）',1,8,8],
  failureField,
  ['Backup1Seconds','第一备用周期（秒）',5,80,30],
  ['Backup2Seconds','第二备用周期（秒）',5,80,60],
   ['OrdinarySeconds','普通线路周期（秒）',10,3600,600]
 ]
  const stabilityFields=[
  ['CooldownMinutes','切换冷却（分钟）',0,120,15],
  ['ProtectionMinutes','保护期（分钟）',0,120,10],
  ['RecoverySuccesses','恢复所需连续成功次数',1,10,5],
  ['KeepAliveSeconds','保活间隔（秒）',0,600,0],
  ['BackgroundParallel','后台探测并发',1,12,4]
  ]
 const kernelFields=[
  ['KeepAliveIdle','保活前空闲（秒）',0,3600,0],
  ['Mtu','TUN MTU（字节）',0,9000,0],
  ['UdpTimeout','TUN UDP 超时（秒）',0,600,0]
 ]
 const downloadIntervals=[0,60,180,360]
 const field=key=>$('strategy-'+key)
 let request=0,current=null

  window.strategyModeLabel=mode=>(Object.hasOwn(modes,mode)?modes[mode]:modes.stable)[0]
  window.policyLabel=()=>{
  const failures=d.strategy?.FailoverFailures??3
  if(d.pinned)return '主线已固定 · 故障时需手动换线'
  switch(d.strategy?.Mode){
   case 'manual':return '固定使用 · 故障时需手动换线'
    case 'performance':case 'speed':case 'latency':
     return `${strategyModeLabel(d.strategy.Mode)} · 持续改善后换线 · 保护期内仅故障切换`
   default:return `稳定优先 · 连续 ${failures} 次失败才验证备用 · 不自动切回`
  }
 }

 let lastStatus='',online
 window.refreshStrategy=()=>{
  if(activeDialog!=='strategy')return
  const routeIds=[d.active,d.preferred,d.secondary,...(d.backups||[])]
   const active=node(d.active)
   const key=JSON.stringify([routeIds.map(id=>[id,node(id)?.name]),d.pinned,d.paused,d.dead,d.changing,d.missing1,d.missing2,active?.fail,active?.confirmed,active?.testing,d.strategy])
  if(key!==lastStatus){lastStatus=key;showStatus()}
 }
 function showStatus(reply){
  if(reply)online=reply.online
  const active=d.dead?null:node(d.active)
  const savedMode=Object.hasOwn(modes,d.strategy?.Mode)?d.strategy.Mode:'stable'
  const mode=field('form').elements.Mode.value
   const fixed=savedMode==='manual'||!!d.pinned
   const failures=fixed?active?.fail:active?.confirmed
  const threshold=field('FailoverFailures')
  threshold.disabled=mode==='manual'
  field('minus').disabled=threshold.disabled||+threshold.value<=1
  field('plus').disabled=threshold.disabled||+threshold.value>=10
   const limit=d.strategy?.FailoverFailures??3
   const network=online==null?'':online?' · 本机网络可用':' · 本机断网，探测与计数暂停'
  const downloadChanged=Number(field('DownloadMinutes').value)!==(d.strategy?.DownloadMinutes??0)
   field('status').textContent=`生效中 · ${modes[savedMode][0]}${mode!==savedMode||Number(threshold.value)!==limit||downloadChanged?' · 修改待保存':''}${network}`
   field('probe').textContent=d.changing?'正在验证或切换':active?.testing?'主线路正在探测':!active?'等待主线探测':''
   field('policy').textContent=policyLabel()
  field('paused').hidden=d.paused!==true
  const routeName=id=>node(id)?.name||'线路信息暂不可用'
  function route(label,name,tag){
   return `<div><dt>${label}</dt><dd title="${esc(name)}">${esc(name)}</dd>${tag?`<dd class="strategy-tag">${tag}</dd>`:''}</div>`
  }
  field('routes').innerHTML=route('主线',active?.name||'等待线路',active&&d.pinned===d.active?(savedMode==='manual'?'手动固定':btn('解除固定',"send('auto')",'outline')):'')+
   [d.preferred,d.secondary].map((id,i)=>route(`指定备用 ${i+1}`,id?routeName(id):(i?d.missing2:d.missing1)?'节点缺失，保留指定':'未指定')).join('')
  const backups=d.backups||[]
  field('order').hidden=!backups.length
  field('order').innerHTML=backups.map(id=>{
   const name=esc(routeName(id))
   return `<li><span title="${name}">${name}</span></li>`
  }).join('')
  field('noBackups').hidden=!!backups.length
   field('failureCount').textContent=!Number.isFinite(failures)?'暂无主线失败计数':fixed?`连续失败 ${failures} 次 · 手动换线`:`多目标连续失败 ${failures} / ${limit} 次`
  const progress=field('progress')
   progress.hidden=!Number.isFinite(failures)||fixed
  progress.max=limit
   progress.value=Number.isFinite(failures)?Math.min(failures,limit):0
  progress.setAttribute('aria-valuetext',field('failureCount').textContent)
 }

 function validWeb(value,httpsOnly=false){
  if(!(httpsOnly?/^https:\/\//i:/^https?:\/\//i).test(value)||/[\s#\\]/.test(value))return false
  try{
   const url=new URL(value)
   return !!url.hostname&&!url.username&&!url.password
  }catch{return false}
 }

 function ipAddress(value){
  if(/^\d{1,3}(\.\d{1,3}){3}$/.test(value))return value.split('.').every(part=>+part<=255)
  return /^[a-f0-9:.]+$/i.test(value)&&value.includes(':')&&validWeb(`http://[${value}]/`)
 }

 function save(event){
  event.preventDefault()
  if(d.busy||current!=null)return
  const strategy={Mode:field('form').elements.Mode.value}
  function invalid(key,text){
   field('error').textContent=text
   const input=field(key)
   const details=input.closest('details')
   if(details)details.open=true
   input.focus()
  }
  for(const [key,label,min,max] of [...fields,...stabilityFields,...kernelFields]){
   const text=field(key).value
   const value=Number(text)
    if(!/^\d+$/.test(text)||value<min||value>max)
    return invalid(key,`${label}：请输入有效整数。`)
   if(key==='KeepAliveSeconds'&&value>0&&value<15)
    return invalid(key,'保活间隔请输入 0 或 15–600 秒。')
   strategy[key]=value
  }
  if(strategy.Backup2Seconds<strategy.Backup1Seconds)return invalid('Backup2Seconds','第二备用周期不能短于第一备用。')
  strategy.SameRegion=field('SameRegion').checked
  strategy.StopOnExhaustion=field('StopOnExhaustion').checked
  const downloadMinutes=Number(field('DownloadMinutes').value)
  strategy.DownloadMinutes=downloadIntervals.includes(downloadMinutes)?downloadMinutes:0
  for(const key of ['TestUrl','AlternateUrl']){
   const value=field(key).value.trim()
   if(value.length>2048||value&&!validWeb(value))
    return invalid(key,'请输入不超过 2048 字符、不含凭据或片段的 HTTP(S) 测速地址。')
   strategy[key]=value
  }
  strategy.TcpConcurrent=field('TcpConcurrent').checked
  strategy.IPv6=field('IPv6').checked
  strategy.TunStack=field('TunStack').value
  for(const key of ['NodeDns','Dns']){
  const dns=[...new Set(field(key).value.trim().split(/[,，\s]+/).filter(Boolean))]
  if(dns.length>4||dns.some(value=>value.length>512||!ipAddress(value)&&!validWeb(value,true)))
   return invalid(key,'DNS 最多填写 4 个 IP 地址或 HTTPS DoH URL。')
  strategy[key]=dns.join(', ')
  }
  field('error').textContent=''
  field('save').disabled=true
  current=++request
  send('strategySave',{request,strategy})
 }

 window.strategyReply=reply=>{
  if(activeDialog!=='strategy'||reply.request!==request)return
  if(reply.saved){current=null;hide();return}
  current=null
  field('save').disabled=false
  if(reply.error)field('error').textContent=reply.error
  showStatus(reply)
 }

 window.strategyDialog=()=>{
   const settings=d.strategy||{}
   const mode=Object.hasOwn(modes,settings.Mode)?settings.Mode:'stable'
  const downloadMinutes=downloadIntervals.includes(settings.DownloadMinutes)?settings.DownloadMinutes:0
  function numberInput([key,label,min,max,fallback]){
   return `<label for="strategy-${key}">${label}</label><input id="strategy-${key}" type="number" min="${min}" max="${max}" step="1" value="${esc(String(settings[key]??fallback))}"${key==='KeepAliveSeconds'?' aria-describedby="strategy-keepAliveHint"':''}>`
  }
  current=null
  request++
  panel('线路策略',`<form id="strategy-form" novalidate>
    <fieldset class="strategy-modes" aria-describedby="strategy-modeNote">
     <legend>切换策略</legend>
     ${Object.entries(modes).map(([key,[label,summary]])=>`<label class="strategy-card">
      <span><input type="radio" name="Mode" value="${key}" ${key===mode?'checked':''}><b>${label}</b></span>
      <small>${summary}</small>
     </label>`).join('')}
    </fieldset>
    <p id="strategy-modeNote" aria-live="polite">${modes[mode][2]}</p>
    <section class="strategy-surface" aria-labelledby="strategy-routesHeading">
     <div class="strategy-row">
      <h3 id="strategy-routesHeading">主线与备用</h3>
      <button type="button" class="link" id="strategy-refresh">刷新状态</button>
     </div>
     <div aria-live="polite">
       <p id="strategy-status"></p>
       <p id="strategy-policy"></p>
       <p id="strategy-probe"></p>
      <p id="strategy-paused" hidden>当前组流量已暂停</p>
      <dl id="strategy-routes"></dl>
      <p id="strategy-orderLabel">可接管顺序</p>
      <ol id="strategy-order" aria-labelledby="strategy-orderLabel"></ol>
      <p id="strategy-noBackups" hidden>暂无可接管线路</p>
     </div>
     <div class="strategy-row strategy-backup">
      <small>备用需通过复测。</small>
      <button type="button" class="link" id="strategy-lines">去线路页指定备用</button>
     </div>
    </section>
    <div class="strategy-surface strategy-row strategy-failures">
     <div>
      <p id="strategy-failureCount" role="status"></p>
      <progress id="strategy-progress" aria-label="主线连续失败进度"></progress>
     </div>
     <div class="strategy-threshold"><label for="strategy-FailoverFailures">连续失败阈值</label>
      <button type="button" id="strategy-minus" aria-label="减少一次">−</button><input id="strategy-FailoverFailures" type="number" min="1" max="10" step="1" value="${esc(settings.FailoverFailures??3)}"><button type="button" id="strategy-plus" aria-label="增加一次">+</button></div>
    </div>
     <p class="strategy-routing">${d.direct?'直连模式已暂停分流。':d.global?'全局模式已暂停服务分流和自定义规则。':'规则模式下，自定义规则优先于服务分流。'}</p>
    <div class="strategy-surface strategy-download">
     <div class="strategy-row">
       <label for="strategy-DownloadMinutes">定时下载测速周期</label>
      <select id="strategy-DownloadMinutes" aria-describedby="strategy-downloadHint">${downloadIntervals.map(minutes=>`<option value="${minutes}"${minutes===downloadMinutes?' selected':''}>${minutes?`每 ${minutes} 分钟`:'关闭（默认）'}</option>`).join('')}</select>
     </div>
      <small id="strategy-downloadHint">每次最多下载 ${d.speed?.budgetMiB??8} MiB 正文，受每日自动预算约束；另有协议开销。${d.speed?.autoCandidates?'候选自动下载已开启。':'候选自动下载未开启。'}关闭周期后仍可手动测试。</small>
    </div>
    <details id="strategy-stability">
     <summary tabindex="0">稳定性选项</summary>
     <div class="strategy-advanced strategy-stability">
      <div class="strategy-fields">${stabilityFields.map(entry=>`<div>${numberInput(entry)}${entry[0]==='KeepAliveSeconds'?'<small id="strategy-keepAliveHint">0 沿用内核；或填 15–600。</small>':''}</div>`).join('')}</div>
      <label class="strategy-toggle"><input id="strategy-SameRegion" type="checkbox"${settings.SameRegion===true?' checked':''}>自动切换仅限主线当前地区</label>
      <label class="strategy-toggle"><input id="strategy-StopOnExhaustion" type="checkbox" aria-describedby="strategy-exhaustionHint"${settings.StopOnExhaustion===true?' checked':''}>指定备用耗尽时暂停该组流量</label>
      <small id="strategy-exhaustionHint">主线仅使用指定备用。耗尽后拒绝该组新连接，复测恢复后再放行。未指定备用时等待原线路恢复。</small>
      <label for="strategy-AlternateUrl">备用 204 测速地址（可选）</label>
      <input id="strategy-AlternateUrl" maxlength="2048" placeholder="https://…/generate_204" value="${esc(settings.AlternateUrl??'')}">
     </div>
    </details>
    <details id="strategy-advanced">
     <summary tabindex="0">高级参数</summary>
     <div class="strategy-advanced">
      <small>Windows 判定断网后暂停探测，恢复时重新计数。主线路常规检测周期沿用测速设置；故障时会加快复测。超时按单次请求计算，普通线路失败后也可提前复测。</small>
      <div class="strategy-fields">${fields.filter(entry=>entry!==failureField).map(entry=>`<div>${numberInput(entry)}</div>`).join('')}</div>
      <label for="strategy-TestUrl">自定义测速地址</label><input id="strategy-TestUrl" maxlength="2048" placeholder="https://…/generate_204" value="${esc(settings.TestUrl||'')}">
      <small>测速地址应返回 HTTP 204。留空沿用内置测速地址。自定义时请同时填写不同主机的备用测速地址，否则单点故障不会触发换线。</small>
      <label for="strategy-Dns">内核 DNS</label><textarea id="strategy-Dns" rows="2" placeholder="1.1.1.1, https://1.0.0.1/dns-query">${esc(settings.Dns||'')}</textarea>
      <small>最多 4 个 IP 或 HTTPS DoH URL，以逗号或换行分隔。留空时沿用原设置。DNS 仅应用于本内核。</small>
      <label for="strategy-NodeDns">节点域名 DNS</label><textarea id="strategy-NodeDns" rows="2" placeholder="留空沿用原解析策略">${esc(settings.NodeDns||'')}</textarea>
      <label><input type="checkbox" id="strategy-TcpConcurrent" ${settings.TcpConcurrent!==false?'checked':''}> 多地址并发 TCP 连接</label>
      <label><input type="checkbox" id="strategy-IPv6" ${settings.IPv6!==false?'checked':''}> 启用 IPv6 解析</label>
      <label for="strategy-TunStack">TUN 协议栈</label><select id="strategy-TunStack">${['mixed','system','gvisor'].map(v=>`<option ${(settings.TunStack||'mixed')===v?'selected':''}>${v}</option>`).join('')}</select>
      <div class="strategy-fields">${kernelFields.map(entry=>`<div>${numberInput(entry)}</div>`).join('')}</div>
      <small>0 沿用默认策略。空闲 15–3600 秒，MTU 1280–9000，UDP 10–600 秒。双栈网络建议保留 IPv6。</small>
      <p class="hint">修改内核参数会重新验证并切换内核，已有连接可能中断。</p>
     </div>
    </details>
    </form>`,'strategy',`<p id="strategy-error" role="alert"></p>${btn('取消','hide()')}
     <button type="submit" id="strategy-save" class="solid" form="strategy-form">保存策略</button>`)
  const form=field('form')
  online=undefined
  lastStatus=''
  const threshold=field('FailoverFailures')
  threshold.oninput=()=>showStatus()
  field('plus').onclick=()=>{threshold.stepUp();showStatus()}
  field('minus').onclick=()=>{threshold.stepDown();showStatus()}
   form.onchange=event=>{
   if(event.target===field('DownloadMinutes'))showStatus()
    if(event.target.name==='Mode'){
    if(event.target.value==='manual'&&(!threshold.value||!threshold.validity.valid))threshold.value=settings.FailoverFailures??3
    showStatus()
   }
   if(event.target.name==='Mode')field('modeNote').textContent=modes[event.target.value][2]
  }
  form.onsubmit=save
  field('lines').onclick=()=>{
   if(current!=null)return
   go('lines')
   if(page==='lines'&&!activeDialog)$('q')?.focus()
  }
  field('refresh').onclick=()=>{if(!d.busy&&current==null)send('strategyStatus',{request:++request})}
   showStatus()
  }

  const portField=key=>$('local-port-'+key)
  const portState=()=>({configured:d.strategy?.Port??0,port:d.dead?null:d.port})
  let portDraft=null,portPending=null,portRequest=0,portMessage=''
  const portDraftFor=configured=>({mode:configured?'manual':'auto',value:configured?String(configured):''})
  const portUrl=(scheme,port)=>port?`${scheme}://127.0.0.1:${port}`:'—'

  window.localPortEntry=()=>{
   const {configured,port}=portState()
   const {mode,value}=portDraft??portDraftFor(configured)
   const locked=d.busy||portPending?' disabled':''
   return `<section id="local-port-card" class="panel local-port-card" aria-labelledby="local-port-heading">
    <div class="between"><h2 id="local-port-heading">本机混合代理端口</h2><span id="local-port-listening" role="status">${port?'正在监听':'未监听'}</span></div>
    <p>仅监听 127.0.0.1，同一端口提供 HTTP 和 SOCKS5 代理。更改端口会重载内核，现有连接可能需要重连。</p>
    <div class="local-port-addresses">${[['http','HTTP'],['socks5','SOCKS5']].map(([scheme,label])=>`<div>
     <code id="local-port-${scheme}">${portUrl(scheme,port)}</code>
     <button type="button" id="local-port-copy-${scheme}" class="outline" onclick="localPortAction('copy','${scheme}')"${locked||(!port?' disabled':'')}>复制 ${label}</button>
    </div>`).join('')}</div>
    <form class="local-port-form" novalidate onchange="event.stopPropagation()" onsubmit="localPortAction('save');return false">
     <div><label for="local-port-mode">端口模式</label>
      <select id="local-port-mode" onchange="localPortEdit()"${locked}>
       <option value="auto"${mode==='auto'?' selected':''}>自动分配</option>
       <option value="manual"${mode==='manual'?' selected':''}>手动固定</option>
      </select>
     </div>
     <div id="local-port-manual"${mode==='manual'?'':' hidden'}><label for="local-port-input">固定端口</label>
      <input id="local-port-input" type="text" inputmode="numeric" maxlength="5" placeholder="1024–65535" value="${esc(value)}" oninput="localPortEdit()"${locked}>
     </div>
     <button type="button" id="local-port-check" class="outline" onclick="localPortAction('check')"${locked|| (mode==='auto'?' disabled':'')}>检查冲突</button>
     <button type="submit" id="local-port-save" class="solid"${locked}>保存端口</button>
    </form>
    <small id="local-port-configured">${configured?`已保存：固定 ${configured}`:'已保存：自动分配'}</small>
    <p id="local-port-message" role="status">${esc(portMessage)}</p>
   </section>`
  }

  window.refreshLocalPort=(state=portState())=>{
   if(!portField('card'))return
   const {configured,port}=state
   const {mode,value}=portDraft??portDraftFor(configured)
   const locked=!!(d.busy||portPending)
   if(!portDraft){
    portField('mode').value=mode
    if(portField('input').value!==value)portField('input').value=value
   }
   portField('manual').hidden=mode!=='manual'
   for(const key of ['mode','input','save'])portField(key).disabled=locked
   portField('check').disabled=locked||mode==='auto'
   for(const scheme of ['http','socks5']){
    portField(scheme).textContent=portUrl(scheme,port)
    portField('copy-'+scheme).disabled=locked||!port
   }
   const listening=port?'正在监听':'未监听'
   if(portField('listening').textContent!==listening)portField('listening').textContent=listening
   portField('configured').textContent=configured?`已保存：固定 ${configured}`:'已保存：自动分配'
   if(portField('message').textContent!==portMessage)portField('message').textContent=portMessage
  }

  window.localPortEdit=()=>{
   portDraft={mode:portField('mode').value,value:portField('input').value}
   portMessage=''
   refreshLocalPort()
  }

  window.localPortAction=(action,scheme)=>{
   if(d.busy||portPending)return
   const {mode,value}=portDraft??portDraftFor(portState().configured)
   const port=mode==='manual'?Number(value):0
   if(action!=='copy'&&mode==='manual'&&(!/^\d{1,5}$/.test(value)||port<1024||port>65535)){
    portMessage='请输入 1024–65535 之间的整数。'
    refreshLocalPort();portField('input').focus();return
   }
   const request=++portRequest
   const timer=setTimeout(()=>{
    if(portPending?.request!==request)return
    portPending=null
    portMessage='未收到操作结果，请查看当前设置后重试。'
    refreshLocalPort()
   },90000)
   portPending={request,action,timer}
   portMessage=action==='save'?'正在验证并保存…':''
   refreshLocalPort()
   const op={save:'localPortSave',check:'localPortCheck',copy:'localPortCopy'}[action]
   send(op,{request,port,scheme})
  }

  window.localPortReply=reply=>{
   if(portPending?.request!==reply.request)return
   const {action,timer}=portPending
   clearTimeout(timer);portPending=null
   if(action==='save'&&!reply.error)portDraft=null
   portMessage=reply.error??({save:'端口设置已保存。',check:'端口校验通过；保存时将重新确认。',copy:'已复制代理地址。'})[action]
   refreshLocalPort(reply)
  }
 })()
