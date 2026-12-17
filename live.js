let d,lines=[],index={},page='home',search='',sort='默认顺序',toastTimer,activeDialog='',dirty=false,prevGen=-1,focusEl,priority='',draft
const esc=x=>String(x??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]))
const btn=(label,fn,cls='outline',attr='')=>`<button type="button" class="${cls}" onclick="${fn}" ${attr}>${label}</button>`
const send=(op,args={})=>{
 if(d?.busy&&op!=='quit'&&op!=='appUpdatePick'&&op!=='appUpdateInstall'&&!(op==='benchmark'&&args.mode==='cancel'))return toast('正在处理上一项操作，请稍候','warning')
 window.chrome.webview.postMessage({op,generation:d?.generation,...args})
}
const node=id=>index[id],chip=(label,ok=true)=>`<span class="${ok?'ready':'tag'}">${label}</span>`
const regionCode=r=>({'日本':'jp','香港':'hk','美国':'us','新加坡':'sg'})[r]
const marker=r=>regionCode(r)?flag(regionCode(r)):`<span class="logo">${ico('globe',19)}</span>`
const short=x=>esc(x?.name?.replace(/[\u{1f1e6}-\u{1f1ff}]/gu,'').trim()||x?.name||'等待检测')
const place=x=>`<div class="place">${marker(x.region)}<div><strong title="${esc(x.name)} · ${esc(sourceLabel(x))}">${short(x)}</strong><small class="sub">${esc(x.region)} · ${esc(x.type)}</small></div></div>`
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
 if((page==='connections')!==(p==='connections'))window.chrome?.webview?.postMessage({op:'monitorView',active:p==='connections'})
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
const sourceLabel=x=>d.sources[x.sourceIndex]?.remark||x.source
function latencyThresholds(){
 const {Fast=150,Good=250,Slow=400}=d.ui||{}
 return {Fast:Fast||150,Good:Good||250,Slow:Slow||400}
}
const deepGreenLimit=fast=>Math.min(80,fast-1)
function standardMs(x){
 return x.ms
}
const downloadValue=x=>x.speedTest==='download'?'采样中':x.downloadState||(Number.isFinite(x.speed)?x.speed<1?(x.speed*1000).toFixed(1)+' KB/s':x.speed.toFixed(2)+' MB/s':'未测')
function latency(x,format){
   const {Fast,Good,Slow}=latencyThresholds(),ms=standardMs(x)
   const level=d.dead||x.excluded||x.testing||x.fail||!ms?0:ms<=deepGreenLimit(Fast)?5:ms<=Fast?4:ms<=Good?3:ms<=Slow?2:1
   let tone=''
   if(format&&!d.dead&&!x.excluded){
     if(x.testing)tone=' pending'
     else if(x.fail)tone=x.fail>=failLimit()?' failed':' pending'
   }
   const reading=metric(x),signal=level?`<i aria-hidden="true">${[1,2,3,4,5].map(n=>`<em style="height:${n*3}px;opacity:${n<=level?1:.19}"></em>`).join('')}</i>`:''
   const title=`统一延迟 · ${['暂无有效检测','较慢','一般','良好','快','很快'][level]}`
   if(format==='card'){
     const value=level?`${esc(ms)} <small>ms</small>`:esc(reading)
     return `<strong class="delay rank${level}${tone}" title="${title} · ${esc(reading)}">${signal}<span>${value}</span>${level&&x.age>90?'<small class="node-stale">待复测</small>':''}</strong>`
   }
   return `<strong class="delay rank${level}${tone}" title="${title}">${signal}${format?'延迟 ':''}${esc(reading)}</strong>`
}
function editRemark(i){
 const s=d.sources[i]
 panel('编辑订阅备注',`<p>原名　${esc(s.name)}</p><label for="remark">显示名称</label><input id="remark" value="${esc(s.remark)}" placeholder="留空恢复原名" onkeydown="if(event.key==='Enter'&&!event.isComposing)saveRemark(${i})"><p>首页和线路页会同步显示这个备注。</p>${btn('保存备注',`saveRemark(${i})`,'solid block')}`)
 $('remark').select()
}
function saveRemark(index){
 if(d.busy)return toast('正在处理，请稍后保存','warning')
 const remark=$('remark').value.trim()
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
 return composeHome(hero,`<section class="panel stack"><div class="between"><h2>当前线路</h2>${btn('服务分流'+ico('right'),'routing()','link')}</div>${[a,...bs.slice(0,2)].map((x,i)=>x?btn(`<span class="role">${i?'备用 '+i:'主线路'}</span>${marker(x.region)}<b>${short(x)}${sourceChip(x.sourceIndex)}</b><small>${age(x)}</small>${latency(x)}${ico('right')}`,`details('${x.id}')`,'track',`title="${esc(x.name)} · ${esc(sourceLabel(x))}"`):'<p>等待检测结果</p>').join('')}<div class="between rule"><span>${policyLabel()}</span><small>${bs.length?bs.length+' 条备用':'正在寻找备用'}</small></div></section>`+(!d.global&&(d.settings.Google||d.settings.AI)?service():''))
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
 sourcePick=i
 if(area>=0&&!lines.some(x=>inSource(x)&&!x.excluded&&x.region===d.areas[area]))area=-3
 render();$('sourcePick')?.focus()
}
function clearSearch(){
 sourcePick=-1;area=-3;search='';render();$('q')?.focus()
}
let area=-3
const nodeChip=(text,kind='')=>`<small class="node-chip${kind?' '+kind:''}">${esc(text)}</small>`
const nodeRole=x=>x.id===d.active?'主线路':d.preferred===x.id?'指定备用 1':d.secondary===x.id?'指定备用 2':d.backups?.includes(x.id)?'备用':x.info?'订阅提示':''
function nodeTags(x){
  const role=nodeRole(x)
  return [
    x.region&&nodeChip(x.region,'node-region'),
    role&&nodeChip(role,role==='订阅提示'?'node-attention':'node-role'),
    x.type&&nodeChip(x.type,'node-protocol'),
    latency(x,'status'),
    nodeChip('下载 '+downloadValue(x),Number.isFinite(x.speed)?'node-download':'')
  ].filter(Boolean).join(' ')
}
function quality(x,card=false){
  const h=(x.history||[]).slice(-20),ok=h.filter(n=>n>0)
  const jitter=ok.length<2?'—':Math.round(ok.slice(1).reduce((sum,n,i)=>sum+Math.abs(n-ok[i]),0)/(ok.length-1))+' ms'
  const score=x.score!=null?x.score+' 分':'采样中'
  const success=h.length?Math.round(100*ok.length/h.length)+'%':'—'
  const title=`成功率和抖动取最近 ${h.length} 次，评分取近 7 个 UTC 日。柱形越高延迟越大，红色表示失败。`
  const warnings=[x.cooling&&nodeChip('恢复中','node-attention'),x.fail&&nodeChip('连败 '+x.fail,'node-attention')].filter(Boolean).join(' ')
  if(card){
    const bars=h.length>=6?'<svg class="mini-quality" aria-hidden="true" preserveAspectRatio="none" viewBox="0 0 60 14">'+h.map((n,i)=>{
      const height=n>0?Math.min(13,Math.max(3,Math.round(n/27))):13
      return `<rect x="${i*56/(h.length-1)}" y="${14-height}" width="3" height="${height}" rx="1" fill="${n<=0?'#c44b47':n>250?'#c18a3d':'currentColor'}"/>`
    }).join('')+'</svg>':''
    const readings=[['评分',score],['成功率',success],['抖动',jitter]].map(([label,value])=>
      `<span><small>${label}</small><strong>${esc(value)}${label==='评分'?bars:''}</strong></span>`).join('')
    return `<span class="node-card-quality" title="${title}">${readings}${warnings?`<span class="node-card-warnings">${warnings}</span>`:''}</span>`
  }
  return `<span class="quality node-chips" title="${title}">${nodeChip('评分 '+score,'node-score')} ${nodeChip('成功率 '+success)} ${nodeChip('抖动 '+jitter)}${warnings?' '+warnings:''}</span>`
}
function visibleLines(){
 return lines.filter(x=>inSource(x)&&(area===-1?x.excluded:!x.excluded&&(area===-3||(area===-2?x.favorite:x.region===d.areas[area])))&&(x.name+x.region+x.type+x.source+sourceLabel(x)).toLowerCase().includes(search.trim().toLowerCase()))
}
function scanScope(){
 const ids=visibleLines().filter(x=>!x.excluded).map(x=>x.id)
 if(ids.length)send('rescan',{ids})
}
function lineBar(){
 const rows=visibleLines().filter(x=>!x.excluded),ready=rows.filter(x=>x.ready&&!d.dead)
 const busy=d.dead||d.scanning||d.busy
  const {Slow}=latencyThresholds()
  return `<div class="between linehead"><div><h1 class="bigtitle">线路</h1><small>${rows.length} 条候选 · ${ready.length} 近期响应 · ${ready.filter(x=>standardMs(x)>Slow).length} 较慢${d.checking?' · 判重中':''}${d.scanning?' · 全局待测 '+d.remaining:''}</small></div><div class="row">
 ${btn(ico('filter')+'排除节点','filters()')}
 ${btn('检测全部',"send('rescan')",'outline',busy||!lines.some(x=>!x.excluded)?'disabled':'')}
 ${btn(ico('refresh')+'检测当前 '+rows.length+' 条','scanScope()','solid',busy||!rows.length?'disabled':'')}</div></div>`
}
function linesView(){
 const chosen=[node(d.active),...(d.backups||[]).slice(0,2).map(node)]
 const subset=lines.filter(inSource)
 const {Fast,Good,Slow}=latencyThresholds(),deep=deepGreenLimit(Fast)
 return `${lineBar()}<section class="lockline routeband"><div class="routecards">${['主线路','备用 1','备用 2'].map((name,i)=>{
  const x=chosen[i]
  return btn(`<small>${name}${x&&(x.id===d.preferred||x.id===d.secondary)?' · 指定':''}</small><span>${x?short(x):'等待可用线路'}</span>${x?latency(x):''}`,x?`details('${x.id}')`:'','routecard',x?`title="${esc(x.name+' · '+sourceLabel(x))}"`:'disabled')
 }).join('')}</div><div class="between"><small>${policyLabel()}　${d.preferred||d.missing1?btn(d.missing1?'清除缺失备用 1':'清除备用 1',"send('clearBackup')",'link'):''}${d.secondary||d.missing2?btn(d.missing2?'清除缺失备用 2':'清除备用 2',"send('clearSecond')",'link'):''}</small><div class="row">${btn('线路策略','strategyDialog()','link')}${btn(d.global?'分流已暂停':'服务分流','routing()','link')}</div></div></section>
 <div class="between viewstrip"><div class="legend node-facts">统一延迟（ms）${deep?`<span class="delay rank5">≤ ${deep}</span>`:''}<span class="delay rank4">${deep?`${deep+1}–${Fast}`:`≤ ${Fast}`}</span><span class="delay rank3">${Fast+1}–${Good}</span><span class="delay rank2">${Good+1}–${Slow}</span><span class="delay rank1">＞ ${Slow}</span></div><div class="seg">${['卡片','紧凑列表'].map((t,i)=>btn(t,`send('compact',{enabled:${!!i}})`,!!d.settings.Compact===!!i?'active':'',`aria-pressed="${!!d.settings.Compact===!!i}"`)).join('')}</div></div>
 <section class="directory"><div class="regions">${['全部','收藏','已排除',...d.areas].map((r,i)=>{
 let n=subset.filter(x=>i===2?x.excluded:!x.excluded&&(i===0||(i===1?x.favorite:x.region===r))).length
 return !n&&i>2?'':btn(`<span>${esc(r)}</span><small>${n}</small>`,`choose(${i})`,i===area+3?'picked':'')
 }).join('')}</div><div class="browser"><div class="findrow">${sourceMenu()}<input id="q" aria-label="搜索线路" placeholder="搜索节点、订阅备注或地区" value="${esc(search)}" oninput="search=this.value;window.list();document.querySelector('.linehead').outerHTML=lineBar()"><select aria-label="排序" onchange="sort=this.value;list()">${options(['默认顺序','稳定评分','延迟从低到高','最近检测'],sort)}</select></div><div id="list"></div></div></section>`
}
function choose(i){area=i-3;render();document.querySelector('.picked')?.focus()}
function options(a,selected){return a.map(t=>`<option ${t===selected?'selected':''}>${esc(t)}</option>`).join('')}
function list(tick=false){
 if(!$('list'))return
 let items=visibleLines()
 const sortableMs=x=>x.fail?Infinity:standardMs(x)||Infinity
 if(sort==='稳定评分')items.sort((a,b)=>Number(!!a.cooling)-Number(!!b.cooling)||(b.score??-1)-(a.score??-1));else if(sort==='默认顺序')items.sort((a,b)=>Number(a.info)-Number(b.info));else items.sort((a,b)=>sort==='延迟从低到高'?sortableMs(a)-sortableMs(b):(a.age<0?Infinity:a.age)-(b.age<0?Infinity:b.age))
 const compact=d.settings.Compact
 let tmp=document.createElement('div');tmp.id='list';tmp.className=compact?'dense':''
 tmp.innerHTML=items.map(x=>{
  const content=compact?`<b>${short(x)}</b>${sourceChip(x.sourceIndex)}<span class="node-chips">${nodeTags(x)}</span>${quality(x)}`:clayNodeCard(x)
  const inspect=btn(content,`details('${x.id}')`,compact?'inspect node-facts':'inspect node-card',`title="${esc(x.name)} · ${esc(sourceLabel(x))}"`)
  const favorite=btn(ico('star',16,x.favorite),`send('favorite',{id:'${x.id}'})`,'star '+(x.favorite?'fav':''),`aria-label="收藏 ${esc(x.name)}" aria-pressed="${!!x.favorite}"`)
  return `<article data-id="${x.id}" class="station ${x.id===d.active?'current':''}">${inspect}${favorite}</article>`
 }).join('')||`<div class="blank">${area===-2&&!search?'点击线路右上角的星标即可收藏':'没有符合条件的线路'}${btn('清除筛选','clearSearch()','link')}</div>`
 let dest=$('list')
 dest.className=tmp.className
 if(tick&&(dest.matches(':hover')||dest.contains(document.activeElement))&&tmp.children.length===dest.children.length){
 let cards=new Map([...tmp.children].map(el=>[el.dataset.id,el]))
 if([...dest.children].every(el=>cards.has(el.dataset.id))){for(let el of dest.children)sync(el,cards.get(el.dataset.id));return}
 }
 sync(dest,tmp)
 if(!tick)dest.scrollTop=0
}
let dialogAnswer,removalPrompt
function panel(title,content,type='dialog'){
 if(activeDialog)hide(false,false)
 else focusEl=document.activeElement
 activeDialog=type
 $('modal').innerHTML=`<div class="shade" onclick="if(event.target===this)hide()"><aside role="dialog" aria-modal="true" aria-labelledby="dialogTitle" data-dialog="${type}"><div class="between dialog-heading"><h2 id="dialogTitle">${esc(title)}</h2>${btn(ico('close',20),'hide()','smallbtn','aria-label="关闭"')}</div>${content}</aside></div>`
 for(const id of ['hdr','app','foot'])$(id).inert=true
 document.body.style.overflow='hidden'
 const initial=document.querySelector('#modal aside > button[onclick="hide()"]')||
  document.querySelector('#modal .dialog-heading button')
 initial.focus()
}
function confirmPanel(title,content,label,answer,cancel='取消'){
 panel(title,`${content}<div class="dialog-actions">${btn(esc(cancel),'hide()','outline','id="dialogCancel"')}${btn(esc(label),'hide(true)','solid dialog-danger')}</div>`,'confirmation')
 dialogAnswer=answer
 $('dialogCancel').focus()
}
function appUpdateEntry(){
 return `<section class="panel app-update-entry" aria-labelledby="appUpdateTitle">
 <div><h2 id="appUpdateTitle">软件更新</h2><p>当前版本：HiProx ${releaseVersion} · 安装版</p></div>
 <div class="row">${btn(d.autoUpdates?'启动时自动检查 ✓':'开启自动检查',"send('toggleUpdates')",'outline',`aria-pressed="${!!d.autoUpdates}"`)}
  ${btn(d.downloading?'检查中…':d.updateReady?(d.legacyBuild?'打开 GitHub 发布页':'安装并重启'):'检查更新',"send('appUpdatePick')",'solid',d.downloading?'disabled':'')}</div>
  <small role="status">${esc(d.updateStatus||(d.legacyBuild?'从 GitHub Releases 检查更新。请下载统一安装包 HiProx-Setup.exe，退出 HiProx 后手动安装。':'从 GitHub Releases 检查并下载新版，确认后重启安装。'))}</small>
 <div class="row">${!d.sources?.length?btn('导入旧版配置','legacyPrompt()','outline'):''}${btn('卸载 HiProx','uninstallPrompt()','link')}</div>
 </section>`
}
function legacyPrompt(){
 confirmPanel('导入旧版配置','<p>选择旧版 HiProx 的 data 文件夹。将替换当前偏好和规则，导入订阅、收藏和线路策略。旧版文件保留，历史记录和备份不迁移。</p>','选择文件夹',ok=>{if(ok)send('legacyImport')})
}
function uninstallPrompt(){
 panel('卸载 HiProx',`<p>卸载将关闭 HiProx 并恢复原系统代理。默认保留本机配置，重新安装后可继续使用。</p>
 <label><input type="checkbox" id="purgeData">同时永久清除安装版的配置、订阅、缓存和本地备份</label>
 <div class="dialog-actions">${btn('取消','hide()','outline','id="dialogCancel"')}${btn('卸载','removeInstalled()','solid dialog-danger')}</div>`,'uninstall')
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
 <p id="supportBrowser">点击「打开爱发电主页」会使用外部浏览器。</p>
 <div class="dialog-actions">${btn('下次一定','hide()','outline')}${btn('复制链接',"send('supportCopy')",'outline')}${btn('打开爱发电主页',"send('supportOpen')",'solid','aria-describedby="supportBrowser"')}</div>`,'support')
}
function showAppUpdate({version,current,path,hash,token}){
 if(typeof token!=='string'||!token)return
 panel('确认软件更新',`<p class="app-update-version">当前版本：<b>${esc(current)}</b> → 新版本：<b>${esc(version)}</b></p>
 <div class="app-update-file"><p>更新来源：<bdi dir="ltr">${esc(path)}</bdi></p>
 <details><summary tabindex="0">查看 SHA-256 哈希</summary><code dir="ltr">${esc(hash)}</code></details></div>
 <p>已校验更新包，请确认来自可信来源。</p>
 <p>更新将自动重启 HiProx，网络可能短暂断开，现有配置会保留。</p>
 <div class="dialog-actions">${btn('取消','hide()','outline','id="dialogCancel"')}${btn('确认更新','hide(true)','solid')}</div>`,'appUpdate')
 dialogAnswer=accepted=>{if(accepted)send('appUpdateInstall',{token})}
 $('dialogCancel').focus()
}
function hide(accepted=false,restore=true){
 if(!activeDialog)return
 if(activeDialog==='intake'||activeDialog==='exportNode')resetIntake()
 if(activeDialog==='share'){forgetSecret();shareIndex=-1}
 const answer=dialogAnswer
 dialogAnswer=undefined
 removalPrompt=undefined
 activeDialog=''
 $('modal').innerHTML=''
 document.body.style.overflow=''
 for(const id of ['hdr','app','foot'])$(id).inert=false
 if(restore){
  if(focusEl?.isConnected)focusEl.focus()
  else document.querySelector('#hdr nav [aria-current="page"]')?.focus()
  focusEl=undefined
 }
 answer?.(accepted)
}
document.addEventListener('keydown',e=>{
 if(!activeDialog)return
 if(e.key==='Escape'){e.preventDefault();hide();return}
 if(e.key==='Tab'){
  const controls=[...document.querySelectorAll('#modal aside :is(button,input,textarea,select,a[href],[tabindex]):not(:disabled)')]
  const focusable=controls.filter(el=>el.tabIndex>=0&&el.getClientRects().length)
  const first=focusable[0],last=focusable.at(-1)
  if(e.shiftKey&&document.activeElement===first){e.preventDefault();last.focus()}
  else if(!e.shiftKey&&document.activeElement===last){e.preventDefault();first.focus()}
 }
})
let detailId,pendingBenchmark
const benchmarkModes={tcp:'TCP 入口',standard:'标准延迟',first:'完整首次响应',download:'下载测速'}
function benchmarkAllowed(x,mode){
 if(!x||typeof d.speedBusy!=='boolean'||pendingBenchmark)return false
 if(mode==='cancel')return !!x.speedTest
 return Object.hasOwn(benchmarkModes,mode)&&!d.speedBusy&&!x.speedTest&&!d.dead&&!d.busy&&!x.excluded&&
  (mode!=='tcp'||x.tcpSupported===true)
}
function benchmarkStatus(x){
 if(!x)return '线路已更新，请重新打开节点详情。'
 if(pendingBenchmark?.mode==='cancel'&&pendingBenchmark.id===x.id)return '正在请求取消…'
 if(x.speedTest)return `正在测速：${Object.hasOwn(benchmarkModes,x.speedTest)?benchmarkModes[x.speedTest]:'检测中'}`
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
 return reading('TCP 入口',x?.tcpSupported===false?'不适用':msValue(x?.tcp),x?.tcpAge)+
  reading('标准统一延迟',msValue(x&&standardMs(x)),x?.age)+
  reading('完整首次请求耗时',msValue(x?.first),x?.firstAge)+
  reading('下载速度',x?downloadValue(x):'未测',x?.speedAge)+
  (x?.downloadBytes?reading('首块响应',msValue(x.downloadFirst))+reading('已接收',Math.round(x.downloadBytes/1024)+' KiB')+
   reading('正文用时',(x.bodyMs/1000).toFixed(2)+' s')+reading('最长读取间隔',x.gap+' ms'):'')
}
function benchmarkPanel(x){
 const control=(mode,label,cls='outline')=>btn(label,`runBenchmark('${mode}')`,cls,
  `id="benchmark-${mode}" aria-disabled="${!benchmarkAllowed(x,mode)}"${mode==='download'?' aria-describedby="benchmark-traffic"':''}`)
 return `<section class="node-benchmark" aria-labelledby="benchmark-title"><h3 id="benchmark-title">节点测速</h3>
  <dl id="benchmark-readings">${benchmarkReadings(x)}</dl>
  <small>标准统一延迟取最近连续 3 次成功的中位数；不足 3 次时显示最近结果。下方历史保留原始探测值。</small>
  <div class="benchmark-actions">${control('standard','测标准延迟')}${control('tcp','测 TCP 入口')}${control('first','测完整首次响应')}</div>
  <small id="benchmark-traffic">收到首块后按时间和数据量采样，慢线路可延长采样。下载测速单次最多传输 8 MiB 正文，另有协议开销，可能计入订阅流量。</small>
  <div class="benchmark-actions">${control('download','手动测下载','solid')}${control('cancel','取消测速')}</div>
  <p id="benchmark-status" role="status">${benchmarkStatus(x)}</p>
  <p id="benchmark-error" role="alert">${esc(x.speedError)}</p></section>`
}
function updateBenchmark(x){
 const readings=$('benchmark-readings'),html=benchmarkReadings(x)
 if(readings.innerHTML!==html)readings.innerHTML=html
 for(const mode of [...Object.keys(benchmarkModes),'cancel']){
  const button=$('benchmark-'+mode),disabled=String(!benchmarkAllowed(x,mode))
  if(button.getAttribute('aria-disabled')!==disabled)button.setAttribute('aria-disabled',disabled)
 }
 const status=$('benchmark-status'),error=$('benchmark-error'),text=benchmarkStatus(x)
 if(status.textContent!==text)status.textContent=text
 if(error.textContent!==(x?.speedError||''))error.textContent=x?.speedError||''
}
function runBenchmark(mode){
 const x=node(detailId)
 if(activeDialog!=='nodeDetail'||!benchmarkAllowed(x,mode))return
 send('benchmark',{id:x.id,mode})
 pendingBenchmark={id:x.id,mode}
 updateBenchmark(x)
}
function detailMetrics(x){
 return x?`<div class="node-facts"><div class="node-chips">${sourceChip(x.sourceIndex)} ${nodeTags(x)} ${nodeChip(age(x))}</div>${quality(x)}</div>`:''
}
function updateNodeDetail(){
 const x=node(detailId)
 for(const [id,html] of [['detail-metrics',detailMetrics(x)],['detail-history',graph(x)]]){
  const current=$(id),next=document.createElement('div')
  next.id=id;next.innerHTML=html
  sync(current,next)
 }
 updateBenchmark(x)
}
function details(id){
 const x=node(id);if(!x)return
 const active=id===d.active
 detailId=id
 panel(shortName(x),`<div id="detail-metrics">${detailMetrics(x)}</div>
  ${benchmarkPanel(x)}
  <div id="detail-history">${graph(x)}</div>
 ${localActions(x)}
 <div class="hint">${d.global?"<b>全局模式 · 已接管的公网流量跟随主线路</b>":`<b>跟随主线路</b><br>默认流量${d.settings.Google?'':'、Google / Gemini'}${d.settings.AI?'':'、ChatGPT / Claude'}${d.settings.Google||d.settings.AI?'<br><br><b>保持独立选路</b><br>'+[d.settings.Google?'Google / Gemini':'',d.settings.AI?'ChatGPT / Claude':''].filter(Boolean).join('、'):''}`}</div>
 <p>${policyLabel()}</p>
 ${active&&d.pinned===id&&d.strategy?.Mode!=='manual'?btn('解除固定，恢复自动策略',"hide();send('auto')",'outline block'):''}
 ${btn('稳定评分与出口记录  '+ico('right',14),`showLineReport('${id}')`,'outline block')}
 ${!x.excluded&&!active?'<p>手动选择会固定主线，故障时不自动切换。更换可能中断连接并改变出口 IP。</p>':''}
 ${x.excluded||active?'':btn('验证并固定到此线路',`hide();send('manual',{id:'${id}'})`,'solid block')+(d.preferred===id?btn('清除第一备用',"hide();send('clearBackup')",'outline block'):d.secondary===id?btn('清除第二备用',"hide();send('clearSecond')",'outline block'):btn('设为第一备用',`hide();send('backup',{id:'${id}'})`,'outline block')+btn('设为第二备用',`hide();send('backup2',{id:'${id}'})`,'outline block'))}
 ${btn(x.favorite?'取消收藏':'加入收藏',`hide();send('favorite',{id:'${id}'})`,'outline block')}
  ${btn('调整排除条件',`filters('${id}')`,'outline block')}<small>收藏仅用于快速查找。探测结果不代表特定服务已登录或可用。</small>`,'nodeDetail')
}
function shortName(x){return x.name.replace(/[\u{1f1e6}-\u{1f1ff}]/gu,'').trim()||x.name}
function logs(){panel('运行记录',`<p>本次启动的最近 160 条事件</p>${d.log.map(t=>`<div class="log">${esc(t)}</div>`).join('')||'暂无记录'}`,'logs')}
 function exitPanel(){confirmPanel('退出 HiProx','<p>退出会停止后台检测和内核，恢复此前由本程序接管的系统代理。关闭窗口可继续在托盘运行。</p>','退出并恢复代理',ok=>{if(ok)send('quit')})}
function check(id,label,value){return `<label><input type="checkbox" id="${id}" ${value?'checked':''}>${esc(label)}</label>`}
function routing(){
 let p=d.settings
 let sel=(key,label,v,first)=>`<label for="${key}">${label}</label><select id="${key}"><option value="">${first}</option>${options(d.areas,v)}</select>`
 panel('服务分流',`<div class="hint"><b>${d.global?'全局模式 · 服务分流已暂停':'规则模式 · 按顺序匹配'}</b><p>${d.global?'主线路地区仍然有效。自定义规则和服务分流将在切回规则模式后恢复。':'局域网直连 → 自定义规则 → .cn 直连 → 服务分流 → 国内 IP 直连 → 主线路。命中即停止。'}</p></div>${sel('region','默认线路',p.Region,'自动选择')}${sel('google','Google / Gemini',p.Google,'跟随主线路')}${sel('ai','ChatGPT / Codex / Claude',p.AI,'跟随主线路')}${check('strict','严格锁定指定地区',p.Strict)}<div class="hint">地区按节点名识别。未严格锁定时，指定地区不可用可跨区。修改分流会重新验证线路，已有连接可能需要重连。</div>${btn('保存并验证',"setRouting()",'solid block')}`)
}
function setRouting(){
 let args={google:$('google').value,ai:$('ai').value,region:$('region').value,strict:$('strict').checked}
 hide();send('routing',args)
}
function filters(id){
 draft=new Set(d.settings.Exclude)
 let types=[...new Set(lines.map(x=>x.type))]
 let labels=[...d.areas.map(t=>'地区/'+t),...types.map(t=>'协议/'+t),'提示信息','重复节点','入口重复','出口重复']
 let group=(arr)=>arr.map(t=>`<label><input type="checkbox" data-ex="${esc(t)}" ${draft.has(t)?'checked':''} onchange="updateFilter(this)">${t==='重复节点'?'配置重复':esc(t.replace(/^(地区|协议)\//,''))}</label>`).join('')
 panel('排除设置',`<p>勾选后不再参与自动选择。按名称识别地区，也会排除配置相同的别名。</p><h3>地区</h3><div class="choices">${group(labels.slice(0,d.areas.length))}</div><h3>协议与其他</h3><div class="choices">${group(labels.slice(d.areas.length,-3))}</div><h3>重复节点</h3><div class="choices">${group(labels.slice(-3))}</div><small>入口按解析 IP 和端口比较。勾选出口重复后，通过各节点访问 api.ipify.org 查询公网 IP。优先保留当前线路，未能确认的保留。后台检测期间结果会更新。</small><h3>名称关键词</h3><input id="words" placeholder="用逗号分隔" value="${esc(d.settings.Keywords)}"><h3>单独排除</h3><input id="find" placeholder="搜索线路" oninput="filterNames()" value="${id?esc(node(id).name):''}"><div id="names"></div><div class="asideFooter"><small>新配置通过验证后生效，已有连接可能需要重连。</small>${btn('保存并验证','applyEx()','solid block')}${btn('清空所有选择','clearEx()','link block')}</div>`,'filters')
 filterNames()
}
function updateFilter(el){el.checked?draft.add(el.dataset.ex):draft.delete(el.dataset.ex)}
function clearEx(){draft.clear();$('words').value='';document.querySelectorAll('aside [data-ex]').forEach(x=>x.checked=false)}
function filterNames(){
 let q=$('find').value.toLowerCase()
 $('names').innerHTML=lines.filter(x=>(x.name+x.source+sourceLabel(x)).toLowerCase().includes(q)).map(x=>`<label><input type="checkbox" data-ex="${esc(x.key)}" ${draft.has(x.key)?'checked':''} onchange="updateFilter(this)"><span>${short(x)}${sourceChip(x.sourceIndex)}</span></label>`).join('')||'<p>暂无匹配线路</p>'
}
function applyEx(){let keywords=$('words').value;hide();send('filters',{keywords,exclude:[...draft]})}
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
 if(document.body.dataset)document.body.dataset.page=page;appearance();header();$('app').innerHTML=({connections:monitorPage,stats:statsPage,vault:vaultPage,events:eventsPage,tools:toolsPage,home,rules:rulesView,lines:linesView,settings,subs,diagnostics:()=>extraTabs()+diagnostics()})[page]();list()
}
window.addEventListener('error',e=>{if(window.chrome?.webview)window.chrome.webview.postMessage({op:'error',line:e.lineno})})
// Keep focused controls and open lists in place while live metrics change.
function sync(el,src){
 if(!el||!src)return
 if(el.nodeType!==src.nodeType||el.nodeName!==src.nodeName){el.replaceWith(src.cloneNode(true));return}
 if(el.nodeType===3){if(el.data!==src.data)el.data=src.data;return}
 if(el.nodeType!==1)return
 if(el.isEqualNode?.(src))return
 if(el.tagName==='INPUT'||el.tagName==='SELECT')return
 if(el.classList?.contains('marks')&&src.classList.contains('marks'))return
 if(el.tagName==='svg'&&el.classList.contains('scene')&&el.dataset.area===src.dataset.area)return
 for(const a of Array.from(el.attributes))if(!src.hasAttribute(a.name))el.removeAttribute(a.name)
 for(const a of src.attributes)if(el.getAttribute(a.name)!==a.value)el.setAttribute(a.name,a.value)
 while(el.childNodes.length>src.childNodes.length)el.lastChild.remove()
 Array.from(src.childNodes).forEach((child,i)=>el.childNodes[i]?sync(el.childNodes[i],child):el.append(child.cloneNode(true)))
}
let reportId
function showLineReport(id){
 reportId=id
 panel('线路稳定性','<p>正在读取本地记录…</p>','lineReport')
 send('stability',{id})
}
function reportResult(r){
 if(activeDialog!=='lineReport'||reportId!==r.id||d.generation!==r.generation)return
 const x=node(r.id),ip=r.entries[0],pct=r.n?Math.round(100*r.good/r.n)+'%':'—'
 const rating=r.observations<2?'样本不足':r.week===0?'未观察到变化':r.week<3?'偶有变化':'频繁变化'
 panel('线路稳定性',`<div class="between"><b>${short(x)}</b><b class="tag">${r.score==null?'采样中':r.score+' 分'}</b></div>
 <p>${r.n} 次探测 · 成功 ${pct} · 平均 ${r.good?r.mean+' ms':'—'} · 抖动 ${r.good>1?r.jitter+' ms':'—'}</p>
 <small>近 7 个 UTC 日 · 已归属的网站检测 ${r.sites} 次${r.sites?' · 可用 '+r.rate+'%':''}。至少 3 次探测后评分，缺项按已有权重折算。</small>
 ${r.required?'<p class="hint">故障冷却剩余 '+r.cooldown+' 分钟 · 连续成功 '+r.recover+' / '+r.required+' 次</p>':''}
 <div class="hint"><b>出口 IP · ${rating}</b><p>${ip?esc([ip.ip,ip.region,ip.provider,ip.asn].filter(Boolean).join(' · ')):'尚未观测'}</p>
 <small>24 小时内变化 ${r.day} 次 · 7 天内 ${r.week} 次${ip?'<br>本次观测跨度 '+r.since+' 分钟 · 最后观测 '+esc(r.seen):''}</small></div>
 ${r.error?'<p role="alert">'+esc(r.error)+'</p>':''}
 ${btn('检测此节点出口和 ASN',`send('lookupExit',{id:'${r.id}'})`,'outline block',x.excluded||d.dead?'disabled':'')}
 <small>通过该节点访问 ipwho.is 查询出口及运营商。不会切换主线。主线自动监测在首页设置。</small>
 <details><summary>评分依据与出口历史</summary><p>成功率 35% · 出口稳定 25% · 抖动 15% · 网站可用 15% · 平均延迟 10%。观测之间可能发生未记录的变化。</p>
 ${r.entries.map(v=>'<p>'+esc([v.time,v.ip,v.region,v.provider,v.asn].filter(Boolean).join(' · '))+'</p>').join('')||'暂无记录'}</details>
 ${btn('返回节点详情',`details('${r.id}')`,'link block')}`,'lineReport')
}
function receive(next){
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
 if(next.kind==='conceal'){forgetSecret();if(['intake','exportNode'].includes(activeDialog))hide();return}
 if(next.kind==='share'){shareReply(next);return}
 if(waitingUdp&&!next.busy&&d?.busy)waitingUdp=false
 let first=prevGen!==next.generation,was=d
 d=next;pendingBenchmark=undefined;if(first)rates=[]
 if(d.on&&Date.now()-lastRate>=900){lastRate=Date.now();rates.push([d.rateDown||0,d.rateUp||0]);if(rates.length>60)rates.shift()}
 if(!d.on)rates=[]
 if(JSON.stringify(was?.ui)!==JSON.stringify(d.ui))appearance()
 lines=d.lines||[];index=Object.fromEntries(lines.map(x=>[x.id,x]))
  if(first){prevGen=d.generation;if(sourcePick>=0&&(!d.sources[sourcePick]||d.sources[sourcePick].name!==was?.sources[sourcePick]?.name))sourcePick=-1;if(area>=0&&!lines.some(x=>inSource(x)&&!x.excluded&&x.region===d.areas[area]))area=-3;if(activeDialog&&!['appUpdate','runtime'].includes(activeDialog))hide()}
 if(page==='settings'&&was&&(was.downloading!==d.downloading||was.updateStatus!==d.updateStatus||was.autoUpdates!==d.autoUpdates||was.updateReady!==d.updateReady)){
  const entry=document.querySelector('.app-update-entry')
  if(entry)entry.outerHTML=appUpdateEntry()
 }
 if(page==='settings'&&was&&was.supportUrl!==d.supportUrl){
  const before=supportUrl(was),after=supportUrl(d)
  if(Boolean(before)!==Boolean(after))$('supportEntry').innerHTML=supportEntry()
  if(activeDialog==='support'&&before!==after)hide()
 }
 // The desktop bridge clears each notice after sending it, so identical notices can be separate events.
 if(page==='settings')refreshLocalPort()
 if(activeDialog==='strategy')refreshStrategy()
 if(d.notice)toast(d.notice)
 $('busy').hidden=!d.busy
 refreshFoot()
 if(activeDialog==='runtime'&&(was?.dead!==d.dead||was?.port!==d.port||was?.elevated!==d.elevated||
  JSON.stringify(was?.runtime)!==JSON.stringify(d.runtime)))$('runtime-rows').innerHTML=runtimeReadings()
 if(activeDialog==='nodeDetail'){updateNodeDetail();return}
 if(!first&&was&&['connections','stats','events','tools','vault'].includes(page)){
 if(!activeDialog){
 if(page==='connections'||page==='stats')monitorRefresh()
 if(page==='vault'&&was.busy&&!d.busy)vaultRefresh()
 if(page==='events'&&JSON.stringify(was.log)!==JSON.stringify(d.log))refreshEvents()
 if(page==='tools'&&was.busy&&!d.busy)render()
 }
 return
 }
 if(!first&&was&&JSON.stringify(was.ui)!==JSON.stringify(d.ui)&&!dirty&&!activeDialog&&page!=='rules'){render();return}
 if(page==='settings'&&dirty){
  if(was?.system!==d.system||was?.tun!==d.tun||was?.global!==d.global||first){
   const keep=['boot','connect','auto','interval','notify','warn','parallel','timeout'].map(id=>[$(id).type==='checkbox'?'checked':'value',id])
   const values=keep.map(([prop,id])=>$(id)[prop])
   render();keep.forEach(([prop,id],i)=>$(id)[prop]=values[i]);$('savePrefs').disabled=false;$('prefNote').textContent='有未保存的更改'
  }
  return
 }
 if(page==='rules'&&was){if(first)render();return}
 if(!first&&page==='lines'&&was&&JSON.stringify(was.sources)!==JSON.stringify(d.sources)){
  const menu=$('sourcePick');if(menu)menu.outerHTML=sourceMenu()
 }
 if(first||!was||!d.busy&&page==='subs'&&(was.busy!==d.busy||JSON.stringify(was.sources)!==JSON.stringify(d.sources))){render();return}
 if(activeDialog==='site'){updateSiteDetail();return}
 if(activeDialog)return
 if(page==='settings'){if(was?.busy&&!d.busy&&!dirty||was?.system!==d.system||was?.tun!==d.tun)render();return}
 if(page==='subs'){if(subKey(was)!==subKey(d))render();return}
 if(page==='lines'){
  list(true)
  let tmp=document.createElement('div');tmp.innerHTML=linesView()
  for(let cl of ['.linehead','.lockline','.regions','.viewstrip'])sync(document.querySelector(cl),tmp.querySelector(cl))
  return
 }
 let tmp=document.createElement('main');tmp.id='app';tmp.innerHTML=page==='home'?home():page==='diagnostics'?extraTabs()+diagnostics():linesView();sync($('app'),tmp)
}
window.chrome.webview.addEventListener('message',e=>receive(e.data))
window.chrome.webview.postMessage({op:'ready'})


