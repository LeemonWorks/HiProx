function siteIcon(s){
 if(!siteIcons[s.name])return ico("globe",19)
 return `<img class="site-logo" src="${siteIcons[s.name]}" width="19" height="19" alt="">`
}
function siteReading(s){
 const r=s.result,c=r?.Code,stale=d.websites.interval>0&&s.age>Math.max(60,d.websites.interval*2)
 const tone=s.pending||!r||stale?'idle':c>=200&&c<300?'good':c>=300&&c<400?'redirect':[401,403,429].includes(c)||r.State==='规则拦截'?'warn':'bad'
 const state=s.pending?'检测中':!r?'待检测':stale?'结果已过期':r.State
 const stamp=!r?'':s.age<60?s.age+'秒前':s.age<3600?Math.floor(s.age/60)+'分钟前':Math.floor(s.age/3600)+'小时前'
 const speed=r?.Ms&&!stale?(s.pending?'上次 ':'')+r.Ms+' ms':''
 return {tone,state,stamp,speed}
}
function websites(){
 const w=d.websites
 if(!w)return ''
 const selected=w.sites.filter(s=>s.selected)
 const active=d.active&&!d.dead
 let good=0,attention=0,redirect=0
 const cards=selected.map(s=>{
  const {tone,state,stamp,speed}=siteReading(s)
  if(tone==='good')good++
  if(tone==='redirect')redirect++
  const rank=tone==='good'||tone==='redirect'?s.result.Ms>(d.ui?.Slow||1800)?'slow':s.result.Ms>(d.ui?.Good||900)?'medium':s.result.Ms>(d.ui?.Fast||300)?'normal':'fast':''
  if(tone==='warn'||tone==='bad')attention++
  const symbol=s.pending?'':({good:'✓',redirect:'↗',warn:'!',bad:'×',idle:'–'})[tone]
  return btn(`<span class="site-name">${siteIcon(s)}${esc(s.name)}<i aria-hidden="true">${symbol}</i></span><span class="site-reading"><span>${esc(state)}</span><b class="${rank}">${speed}</b></span>`,`siteDetail('${s.host}')`,`site ${tone}${s.pending?' checking':''}`,`title="${esc(s.host)} · ${stamp||state} ${s.time||''}${s.result?.Code?' · HTTP '+s.result.Code:''}"`)
 }).join('')
 const latest=selected.filter(s=>s.result).sort((a,b)=>a.age-b.age)[0]
 const waiting=selected.length-good-redirect-attention
 const label=!selected.length?'未选择网站':!active?'等待线路':w.running?w.single?'单站复测中':`检测中 ${selected.filter(s=>!s.pending).length}/${selected.length}`:latest?`${good} 成功${redirect?' · '+redirect+' 跳转':''}${waiting?' · '+waiting+' 待更新':''}${attention?' · '+attention+' 需关注':''} · 最近 ${latest.time}`:d.on&&w.interval?'准备检测':'尚未检测'
 const frequency=w.interval?(w.interval<60?w.interval+' 秒':w.interval/60+' 分钟'):'手动'
 return `<section class="sitebox"><div class="between sitehead"><div class="row"><h2>网站连通性</h2><small>${label}${!d.on&&active?' · 仅测试程序内线路':''}</small></div><div class="row">${btn(ico('gear',15)+(w.interval&&selected.length?'每 '+frequency:!selected.length?'选择网站':'仅手动'),'siteSettings()','link')}${btn(ico('refresh',15)+'检测所选网站',"send('testSites')",'link',w.running||!active||!selected.length||d.busy?'disabled':'')}</div></div>
 ${cards?`<div class="sitegrid">${cards}</div>`:''}</section>`
}
let detailHost=''
function siteReport(s){
 const r=s.result,{state,stamp}=siteReading(s)
 return `<p class="site-address">${siteIcon(s)}${esc(s.host)}　${stamp?`上次 ${s.time} · ${stamp}`:'尚未检测'}</p><h3>${esc(state)}${r&&(s.pending||state==='结果已过期')?' · 上次 '+esc(r.State):''}${r?.Code?' · HTTP '+r.Code:''}${r?.Ms?' · '+r.Ms+' ms':''}</h3>
 <p>${r?.State==='规则拦截'?'已命中自定义拦截规则，本次没有发出请求。':r?.State==='跳转'?'已收到跳转响应，未继续访问目标地址。':[401,403,429].includes(r?.Code)?'已收到网站响应，网站要求登录或限制了这次检测请求。':r?.State==='超时'?'6 秒内没有收到响应头。':r?.State==='连接失败'?'未能建立连接，可能是网络、代理或目标网站异常。':'耗时从发起 HTTPS 请求算到收到响应头，包括建立连接的时间。'}</p>`
}
function cannotProbe(s){return !s.selected||!d.active||d.dead||d.websites.running||d.busy}
function siteDetail(host){
 const s=d.websites.sites.find(x=>x.host===host)
 if(!s)return
 detailHost=host
 panel(s.name+' · 网站响应',`<div id="siteReport">${siteReport(s)}</div>
 <div class="hint">检测经过当前分流规则，不带登录信息。收到响应无法验证账号权限或完整页面可用性，也不会触发换线。</div>${btn('单独重测 '+esc(s.name),"send('testSites',{host:detailHost})",'solid block',`id="siteRetry" ${cannotProbe(s)?'disabled':''}`)}${btn('调整检测设置','siteSettings()','outline block')}`,'site')
}
function updateSiteDetail(){
 const s=d.websites.sites.find(x=>x.host===detailHost)
 if(!s?.selected)return hide()
 const report=$('siteReport'),content=siteReport(s)
 if(report.innerHTML!==content)report.innerHTML=content
 $('siteRetry').disabled=!!cannotProbe(s)
}
function siteSettings(){
 const w=d.websites
 panel('网站连通性设置',`<p>开启系统代理或 TUN 后自动检测，最小化到托盘也会继续。可选择仅手动检测，网站响应不会触发换线。</p>
 <label for="sitePeriod">刷新间隔</label><select id="sitePeriod">${[0,15,30,60,120,300].map(n=>`<option value="${n}" ${w.interval===n?'selected':''}>${n?n<60?n+' 秒':n/60+' 分钟':'仅手动'}</option>`).join('')}</select>
 <div class="between"><h3>首页显示的网站 · 拖动排序</h3><div class="row">${btn('全选','selectSites(true)','link')}${btn('清空','selectSites(false)','link')}</div></div>
 <div class="choices sitelist">${w.sites.map((s,i)=>`<label draggable="true" id="order${i}" ondragstart="dragging=this.id" ondragover="event.preventDefault()" ondrop="event.preventDefault();if(dragging)this.before($(dragging))"><input type="checkbox" id="website${i}" ${s.selected?'checked':''}>${siteIcon(s)}${esc(s.name)}</label>`).join('')}</div>
 <label>添加域名（用空格分隔，取消勾选即移除自定义项）<input id="newSites" placeholder="example.org"></label><label>超时秒数<input type="number" id="webTime" min="2" max="30" value="${d.ui?.WebTimeout||6}"></label><p>只向选中网站的首页发送不带账号凭据的 HTTPS 请求，读到响应头即停止。会消耗少量流量。Claude 出口监测和手动深度诊断单独运行。</p>
 ${btn('保存设置','saveSites()','solid block')}`)
}
function selectSites(value){d.websites.sites.forEach((s,i)=>$('website'+i).checked=value)}
function saveSites(){
 if(d.busy)return toast('请等待当前操作完成')
 const hosts=[...document.querySelectorAll('.sitelist input:checked')].map(x=>d.websites.sites[+x.id.slice(7)].host)
 const seconds=+$('sitePeriod').value
 hosts.push(...$('newSites').value.trim().split(/\s+/).filter(Boolean))
 const timeout=+$('webTime').value
 hide();send('siteSettings',{hosts,seconds,timeout})
}
