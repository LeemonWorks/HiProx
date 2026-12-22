function siteIcon(s){
 if(Object.prototype.hasOwnProperty.call(siteIcons,s.name))return `<img class="site-logo" src="${siteIcons[s.name]}" width="19" height="19" alt="">`
 return s.icon?`<span class="site-preset-icon" aria-hidden="true">${esc(s.icon)}</span>`:ico("globe",19)
}
function siteReading(s){
 const r=s.result,c=r?.Code,stale=d.websites.interval>0&&s.age>Math.max(60,d.websites.interval*2)
 const tone=s.pending||!r||stale?'idle':c>=200&&c<300?'good':c>=300&&c<400?'redirect':[401,403,429].includes(c)||['规则拦截','已跳过直连规则'].includes(r.State)?'warn':'bad'
 const state=s.pending?'检测中':!r?'待检测':stale?'结果已过期':r.State
 const relative=Number.isFinite(s.age)&&s.age>=0?elapsed(s.age):''
 const stamp=r?(s.time||relative):''
 const speed=r?.Ms&&!stale?(s.pending?'上次 ':'')+r.Ms+' ms':''
  return {tone,state,stamp,speed,relative}
}
function siteLastCheck(stamp){
 return `<small class="site-last-check"><span>${stamp?'上次检测':'尚未检测'}</span>${stamp?' '+esc(stamp):''}</small>`
}
function websites(){
 const w=d.websites
 if(!w)return ''
 const selected=w.sites.filter(s=>s.selected)
 const active=w.ready??(d.active&&!d.dead)
 let good=0,attention=0,redirect=0
 const cards=selected.map(s=>{
  const {tone,state,stamp,speed}=siteReading(s)
  if(tone==='good')good++
  if(tone==='redirect')redirect++
  const rank=tone==='good'||tone==='redirect'?s.result.Ms>(d.ui?.Slow||1800)?'slow':s.result.Ms>(d.ui?.Good||900)?'medium':s.result.Ms>(d.ui?.Fast||300)?'normal':'fast':''
  if(tone==='warn'||tone==='bad')attention++
  const symbol=s.pending?'':({good:'✓',redirect:'↗',warn:'!',bad:'×',idle:'–'})[tone]
   return btn(`<span class="site-name">${siteIcon(s)}${esc(s.name)}<i aria-hidden="true">${symbol}</i></span><span class="site-reading"><span>${esc(state)}</span><b class="${rank}">${speed}</b></span>${siteLastCheck(stamp)}`,'siteDetail(this.dataset.host)',`site ${tone}${s.pending?' checking':''}`,`data-host="${esc(s.host)}" title="${esc(s.host)}${s.result?.Code?' · HTTP '+esc(s.result.Code):''}"`)
 }).join('')
 const lastChecks=selected.filter(s=>s.result)
 const latest=lastChecks.filter(s=>s.time&&Number.isFinite(s.age)&&s.age>=0).sort((a,b)=>a.age-b.age)[0]
 const waiting=selected.length-good-redirect-attention
 const label=!selected.length?'未选择网站':!active?'等待线路':w.running?w.mode==='direct'?'直连对照中':w.mode==='compare'?'线路对照中':w.single?'单站复测中':`检测中 ${selected.filter(s=>!s.pending).length}/${selected.length}`:lastChecks.length?`${good} 成功${redirect?' · '+redirect+' 跳转':''}${waiting?' · '+waiting+' 待更新':''}${attention?' · '+attention+' 需关注':''}${latest?' · 最近 '+esc(latest.time):''}`:d.on&&w.interval?'准备检测':'尚未检测'
 const frequency=w.interval?(w.interval<60?w.interval+' 秒':w.interval/60+' 分钟'):'手动'
 return `<section class="sitebox"><div class="between sitehead"><div class="row"><h2>网站连通性</h2><small>${label}${!d.on&&active?' · 仅测试程序内线路':''}</small></div><div class="row">${btn(ico('gear',15)+(w.interval&&selected.length?'每 '+frequency:!selected.length?'选择网站':'仅手动'),'siteSettings()','link')}${btn(ico('refresh',15)+'检测所选网站',"send('testSites')",'link',w.running||!active||!selected.length||d.busy?'disabled':'')}</div></div>
 ${cards?`<div class="sitegrid">${cards}</div>`:''}</section>`
}
let detailHost='',siteCompareIds=[]
function siteStages(r, direct=false){
 const p=r?.Stages
 if(!p)return ''
 const phases=[
  [direct?'系统 DNS（可能命中缓存）':'目标 DNS',p.DnsMs,direct?'—':'代理侧不可见'],
  [direct?'TCP 到网站':'TCP 到本机代理',p.TcpMs,'—'],
  ...(!direct?[['本机 CONNECT 应答',p.ConnectMs,'—']]:[]),
  [direct?'TLS':'TLS（含等待代理上游）',p.TlsMs,'—'],
  ['HTTP 至响应头',p.HttpMs,'—']
 ]
 return `<dl class="site-stages">${phases.map(([label,ms,missing])=>`<div><dt>${label}</dt><dd>${ms==null?missing:ms+' ms'}</dd></div>`).join('')}</dl>${p.Failed?`<small>未完成阶段：${esc(p.Failed)}</small>`:''}`
}
function siteHit(r){
 if(!r?.Route)return '实际线路未确认'
 return `实际线路：${esc(r.Route.Name)}${r.Route.Chain&&r.Route.Chain!==r.Route.Name?' · '+esc(r.Route.Chain):''}`
}
function siteSample(r){
 return `${esc(r.State)}${r.Code?' · HTTP '+r.Code:''}${r.Ms?' · '+r.Ms+' ms':''}`
}
function siteComparison(c){
 if(!c)return ''
 const byLine=new Map()
 for(const sample of c.Samples){
  if(!byLine.has(sample.Id))byLine.set(sample.Id,[])
  byLine.get(sample.Id).push(sample)
 }
 const recommended=byLine.get(c.Recommended)?.[0]
 return `<section class="site-extra"><h3>多线路网站对照</h3><p>${esc(new Date(c.At).toLocaleString())} · ${recommended?'本轮建议：'+esc(recommended.Name):'本轮没有符合条件的线路'}</p>
 ${[...byLine.values()].map(samples=>`<div class="site-compare-result"><strong>${esc(samples[0].Name)}</strong>${samples.map(({Result:r},i)=>`<details><summary>第 ${i+1} 次 · ${siteSample(r)}</summary><p>${siteHit(r)}</p>${siteStages(r)}</details>`).join('')}</div>`).join('')}</section>`
}
function siteReport(s){
  const r=s.result,{state,stamp,relative}=siteReading(s)
 const w=d.websites
 const progress=w.running&&w.single===s.host?({direct:'正在检测直连…',compare:'正在对照所选线路…'})[w.mode]:''
  return `<p class="site-address">${siteIcon(s)}${esc(s.host)}　${siteLastCheck(stamp)}${stamp&&relative&&relative!==stamp?`<small>· ${esc(relative)}</small>`:''}</p><h3>${esc(state)}${r&&(s.pending||state==='结果已过期')?' · 上次 '+esc(r.State):''}${r?.Code?' · HTTP '+r.Code:''}${r?.Ms?' · '+r.Ms+' ms':''}</h3>
 <p>${r?.State==='规则拦截'?'已命中拦截规则，本次没有发出请求。':r?.State==='已跳过直连规则'?'自动和代理检测不会执行直连规则。':r?.State==='跳转'?'已收到跳转响应，未继续访问目标地址。':[401,403,429].includes(r?.Code)?'已收到网站响应，网站要求登录或限制了这次检测请求。':r?.State==='超时'?'本次未在配置时限内收到响应头。':'总耗时从探测开始到收到响应头。'}</p>
 ${r?.Stages?`<p>${siteHit(r)}</p>${siteStages(r)}`:''}
 ${progress?`<p role="status">${progress}</p>`:''}
 ${s.direct?`<section class="site-extra"><h3>直连对照 · ${esc(s.directTime)}</h3><p>${siteSample(s.direct)}</p>${siteStages(s.direct,true)}</section>`:''}`
}
function cannotProbe(s){return !s.selected||!(d.websites.ready??(d.active&&!d.dead))||d.websites.running||d.busy}
function siteCompareSelection(){
 const candidates=d.websites.candidates||[]
 const select=$('siteCandidate')
 select.innerHTML='<option value="">请选择线路</option>'+candidates.filter(x=>!siteCompareIds.includes(x.id))
  .map(x=>`<option value="${esc(x.id)}">${esc(x.name)}</option>`).join('')
 $('siteCompareChosen').innerHTML=siteCompareIds.map((id,i)=>btn(esc(candidates.find(x=>x.id===id)?.name||id)+' ×',`changeSiteCandidate(${i})`,'outline')).join('')
}
function changeSiteCandidate(index){
 if(index>=0)siteCompareIds.splice(index,1)
 else{
  const id=$('siteCandidate').value
  if(id&&siteCompareIds.length<4&&!siteCompareIds.includes(id))siteCompareIds.push(id)
 }
 siteCompareSelection()
 updateSiteDetail()
}
function sendSiteComparison(){
 if(siteCompareIds.length<2)return
 send('siteCompare',{host:detailHost,ids:[...siteCompareIds]})
}
function siteDetail(host){
 const s=d.websites.sites.find(x=>x.host===host)
 if(!s)return
 detailHost=host
 siteCompareIds=[]
 panel(s.name+' · 网站响应',`<div id="siteReport">${siteReport(s)}</div><div id="siteComparison"></div>
  <details class="site-extra"><summary>代理检测与隐私</summary><p>代理检测按当前域名和进程规则选择线路，跳过直连规则，不做本地目标 DNS 或 GEOIP 查询。远端 DNS 和 TCP 无法单独计时；TLS 阶段包含等待代理上游建立连接。请求不带登录信息、不跟随跳转，不验证完整页面，也不会自动换线。</p></details>
 <details class="site-extra"><summary>主动对照多条代理线路</summary>
 <p>选择 2–4 条线路，对同一首页各测两次。只有两次都由 monitor 确认命中且返回 2xx 或 3xx 才参与推荐；优先 2xx 次数，再比较平均总耗时。仅代表本轮结果。</p>
 <div class="row site-candidate"><select id="siteCandidate" aria-label="选择对照线路"></select>${btn('添加','changeSiteCandidate(-1)','outline','id="siteAddCandidate"')}</div>
 <div class="row site-chosen" id="siteCompareChosen"></div>
 ${btn('开始线路对照','sendSiteComparison()','outline','id="siteCompareRun" disabled')}
 ${btn('取消对照',"send('siteCancel')",'outline','id="siteCompareCancel" hidden')}
 </details>
 <details class="site-extra"><summary>单次直连对照</summary>
 <p>点击下方确认后，使用系统 DNS 并绕过应用代理。DNS 服务可能看到域名，网站可能看到本机出口 IP。本程序 TUN 开启时不可用；其他 VPN 或系统路由仍可能影响路径。</p>
 ${btn('确认直连并检测一次',"send('siteDirect',{host:detailHost,confirmed:true})",'outline','id="siteDirectRun" disabled')}
  </details>`,'site',btn('调整检测设置','siteSettings()')+
  btn('单独重测 '+esc(s.name),"send('testSites',{host:detailHost})",'solid',`id="siteRetry" ${cannotProbe(s)?'disabled':''}`))
 siteCompareSelection()
 updateSiteDetail()
}
function updateSiteDetail(){
 const s=d.websites.sites.find(x=>x.host===detailHost)
 if(!s?.selected)return hide()
 const report=$('siteReport'),content=siteReport(s)
 if(report.innerHTML!==content)report.innerHTML=content
 const comparison=$('siteComparison'),comparisonKey=s.comparison?.At||''
 if(comparison.dataset.result!==comparisonKey){
  comparison.dataset.result=comparisonKey
  comparison.innerHTML=siteComparison(s.comparison)
 }
 $('siteRetry').disabled=!!cannotProbe(s)
 const unavailable=!!cannotProbe(s)
 $('siteDirectRun').disabled=unavailable||!d.websites.directReady
 $('siteAddCandidate').disabled=unavailable||siteCompareIds.length>=4
 $('siteCompareRun').disabled=unavailable||siteCompareIds.length<2
 $('siteCompareCancel').hidden=!(d.websites.running&&d.websites.mode==='compare'&&d.websites.single===s.host)
}
function siteSettings(){
 const w=d.websites
 panel('网站连通性设置',`<p>开启系统代理或 TUN 后自动检测，最小化到托盘也会继续。可选择仅手动检测，网站响应不会触发换线。</p>
 <label for="sitePeriod">刷新间隔</label><select id="sitePeriod">${[0,15,30,60,120,300].map(n=>`<option value="${n}" ${w.interval===n?'selected':''}>${n?n<60?n+' 秒':n/60+' 分钟':'仅手动'}</option>`).join('')}</select>
 <div class="between"><h3>首页网站 · 每组 6 个</h3><div class="row">${btn('全选','selectSites(true)','link')}${btn('清空','selectSites(false)','link')}</div></div>
 <small>勾选显示，置顶的网站排在最前。同组内可拖动排序。</small>
 <label>筛选预设和自定义网站<input type="search" placeholder="网站名称或域名" oninput="filterSitePresets(this.value)"></label>
 <div class="choices sitelist">${w.sites.map((s,i)=>`<div class="siteOrder" draggable="true" id="order${i}" data-pin="${!!s.pinned}" title="${esc(s.host)}" ondragstart="dragging=this.id" ondragend="dragging=''" ondragover="event.preventDefault()" ondrop="dropSiteR(event,this)"><label><input type="checkbox" id="website${i}" onchange="if(!this.checked)pinSite(${i},false)" ${s.selected?'checked':''}><span class="dragSiteR" aria-hidden="true">⠿</span>${siteIcon(s)}${esc(s.name)}</label>${btn(s.pinned?'已置顶':'置顶',`pinSite(${i})`,'link',`aria-pressed="${!!s.pinned}" aria-label="置顶 ${esc(s.name)}"`)}</div>`).join('')}</div>
  <p id="noSiteMatches" class="note" role="status" hidden>没有匹配的网站。</p>
  <label>添加域名（用空格分隔，取消勾选即移除自定义项）<input id="newSites" placeholder="example.org"></label><label>超时秒数<input type="number" id="webTime" min="2" max="30" value="${d.ui?.WebTimeout||6}"></label><details><summary>代理检测与隐私</summary><p>只向选中网站的首页发送不带账号凭据的 HTTPS 请求，读到响应头即停止。自动检测仅使用代理。服务出口监测和手动深度诊断单独运行。</p></details>`,'siteSettings',
  btn('取消','hide()')+btn('保存设置','saveSites()','solid'))
}
function pinSite(i,value){
 const item=$('order'+i),list=item.parentElement
 const pinned=value??item.dataset.pin!=='true'
 if(String(pinned)===item.dataset.pin)return
 if(pinned)$('website'+i).checked=true
 item.dataset.pin=String(pinned)
 const button=item.querySelector('button')
 button.textContent=pinned?'已置顶':'置顶'
 button.setAttribute('aria-pressed',String(pinned))
 const next=[...list.children].find(x=>x!==item&&x.dataset.pin!=='true')
 list.insertBefore(item,next||null)
 if(value===undefined)button.focus()
}
function dropSiteR(event,target){
 event.preventDefault()
 const from=dragging&&$(dragging)
 dragging=''
 if(!from||from===target||from.parentNode!==target.parentNode||from.dataset.pin!==target.dataset.pin)return
 if(from.compareDocumentPosition(target)&Node.DOCUMENT_POSITION_FOLLOWING)target.after(from)
 else target.before(from)
}
function filterSitePresets(value){
 const query=value.trim().toLowerCase()
 let matches=0
 d.websites.sites.forEach((s,i)=>{
  const match=`${s.name} ${s.host}`.toLowerCase().includes(query)
  $('order'+i).hidden=!match
  if(match)matches++
 })
 $('noSiteMatches').hidden=matches>0
}
function selectSites(value){d.websites.sites.forEach((s,i)=>{
 $('website'+i).checked=value
 if(!value&&$('order'+i).dataset.pin==='true')pinSite(i,false)
})}
function saveSites(){
 if(d.busy)return toast('请等待当前操作完成')
 const checked=[...document.querySelectorAll('.sitelist input:checked')].map(x=>+x.id.slice(7))
 const hosts=checked.map(i=>d.websites.sites[i].host)
 const pins=checked.filter(i=>$('order'+i).dataset.pin==='true').map(i=>d.websites.sites[i].host)
 const seconds=+$('sitePeriod').value
 hosts.push(...$('newSites').value.trim().split(/\s+/).filter(Boolean))
 const timeout=+$('webTime').value
 hide();send('siteSettings',{hosts,pins,seconds,timeout})
}
