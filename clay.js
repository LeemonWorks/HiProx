const clayWrap=html=>`<div class="clayScope"><div class="c">${html}</div></div>`
const clayButton=(title,svg,fn)=>btn(svg==='search'?ico('search',19):artIcon(svg,19),fn,'round',`title="${esc(title)}" aria-label="${esc(title)}"`)
function header(){
 const active=({vault:'settings',tools:'diagnostics',events:'diagnostics'})[page]||page
 const actions=clayButton('搜索 Ctrl + '+(d.ui?.Shortcut||'k').toUpperCase(),'search','palette()')+(page==='home'?clayButton('编辑首页','layers','customize()'):'')+clayButton('运行记录','clock','logs()')+clayButton('设置','gear',"go('settings')")+clayButton('退出程序','power','exitPanel()')
 const dock=menu.filter(([p])=>p!=='settings').map(([p,t,k])=>btn(ico(k,19)+`<span>${t}</span>`,`go('${p}')`,active===p?'active':'',`title="${t}" aria-label="${t}" ${active===p?'aria-current="page"':''}`)).join('')
 $('hdr').innerHTML=`<div class="c"><div class="row mast"><div class="brand flex">${artLogo}HiProx</div><div class="tools flex">${actions}</div></div><div class="dock"><nav>${dock}</nav></div></div>`
}
function exitDialog(){
 const x=d.mainExit||{}
 panel('主线路出口',`<p>${d.on?esc(x.ip||x.state||'尚未检测'):'系统代理和 TUN 均未接管'}　${esc(x.region)} ${x.age>=0?' · '+age(x):''}</p><p>通过当前主线路向 Cloudflare 请求公开的出口信息。单独分流的网站可能使用其他出口。检测结果仅供观察，变化不会触发换线。</p>${btn(x.running?'检测中':'立即检测',"hide();send('mainExit')",'solid block',d.dead||!d.on||x.running?'disabled':'')}<label for="mainPeriod">自动检测间隔</label><select id="mainPeriod">${[0,30,60,120,300].map(n=>`<option value="${n}" ${n===(x.period||0)?'selected':''}>${n?n+' 秒':'仅手动'}</option>`).join('')}</select>${btn('保存间隔',`send('mainPeriod',{seconds:+$('mainPeriod').value});hide()`,'outline block')}${btn('详细诊断',"go('diagnostics')",'link block')}`)
}
function mainBadge(){
 const x=d.mainExit||{},stale=x.age>Math.max(90,(x.period||0)*2+15)
 const label=!d.on?'未接管':x.running?'检测中':!x.ip?(x.state||'点击检测'):stale?'已过期':!x.period?'手动检测':x.count>=2?'出口稳定':'观测中'
 return btn(`<span class="world">${artIcon('globe',21)}</span><span class="addr">主线路出口 IP<strong>${esc(d.on?x.ip||'—':'—')}</strong></span><span class="ok ${label==='出口稳定'?'':'neutral'}">${esc(label)}</span>${artIcon('arrow',16)}`,'exitDialog()','exit',`title="${esc(x.ip||'主线路出口')} ${x.age>=0?age(x):''}"`)
}
function clayModes(){
 return `<div class="modes flex" title="${d.global?'全局 · 服务分流暂停':'路由模式'}"><div class="seg flex">${['规则','全局'].map((n,i)=>btn(n,`changeMode(${!!i})`,!!d.global===!!i?'picked':'',`aria-pressed="${!!d.global===!!i}"`)).join('')}</div>${btn(`TUN<i class="toggle ${d.tun?'yes':''}"></i>`,'tunDialog()','tun',`aria-pressed="${!!d.tun}" title="TUN ${d.tun?'已开启':'已关闭'}" ${d.dead&&!d.tun?'disabled':''}`)}${btn(ico('rules',17),"go('rules')",'glyph','title="自定义规则" aria-label="自定义规则"')}${btn(artIcon('dots',19),'modeHelp()','glyph','title="区别说明" aria-label="区别说明"')}</div>`
}
const dialMarks='<div class="marks" aria-hidden="true">'+Array.from({length:72},(_,i)=>`<i style="transform:rotate(${i*5}deg)"></i>`).join('')+'</div>'
function clayHero(a,fresh,status,tip){
 const rate=(v,label,k)=>{const [n,u]=String(v||'—').split(' ');return `<div><small>${artIcon(k,15)}${label}</small><strong>${esc(n)}</strong> <em>${esc(u)}</em></div>`}
 const time=[Math.floor(d.seconds/3600),Math.floor(d.seconds/60)%60,d.seconds%60].map(n=>String(n||0).padStart(2,'0')).join(':')
 const power=fresh?'添加订阅':d.system?'关闭系统代理':d.tun?'管理 TUN · 开启系统代理请前往设置':'开启系统代理'
 const state=fresh?'待配置':d.tun&&!d.system&&!a?.fail?'TUN 已开启':status
 const disabled=!fresh&&!d.system&&!d.tun&&!usable(a)
 const strat=d.paused?'主线已暂停':{manual:'固定使用',performance:'智能优选',stable:'稳定优先'}[d.strategy?.Mode]||'稳定优先'
 const routeName=fresh?'添加第一份订阅':d.dead?'内核未就绪':!a?'正在寻找线路':short(a)
 const title=a?esc(a.name+' · '+sourceLabel(a)+' · '+age(a)):esc(tip)
 return `<div class="clayScope"><div class="c ${d.on?'':'off'} ${d.busy||d.changing?'wait':''}">
 <div class="tiles"><section class="onoff"><div class="row"><div title="${esc(tip)}"><div class="state flex"><i></i>${state}</div><time>${d.on?time:'— : — : —'}</time></div><div class="louvers"></div></div>
 <div class="dial">${dialMarks}${btn(artIcon('power',44),fresh?'addSource()':d.tun&&!d.system?'tunDialog()':"send('power')",'power',`title="${power}" aria-label="${power}" aria-pressed="${!!d.system}" ${disabled||d.busy?'disabled':''}`)}</div>
 ${btn(rate(d.down,'下载','down')+rate(d.up,'上传','up'),"go('connections')",'rates flex','title="活动连接"')}</section>
 <section class="clay"><div class="route"><div class="row"><small>当前线路</small>${btn(artIcon('lock',14)+strat,'strategyDialog()','badge',`title="${esc(policyLabel())}"`)}</div>
 ${btn((a?marker(a.region):'')+`<strong>${routeName}</strong>`+artIcon('arrow',18),fresh?'addSource()':a?`details('${a.id}')`:"go('lines')",'name',`title="${title}"`)}
 <div class="flex sub">${fresh?'支持订阅链接与本地 YAML':a?sourceChip(a.sourceIndex)+latency(a):'请检查订阅与运行记录'}</div></div>
 <div class="flex mainActions">${fresh?btn('添加订阅或节点','addSource()','change'):btn(artIcon('swap',17)+'更换线路',"go('lines')",'change')+btn(artIcon('route',18),'routing()','glyph','title="服务分流" aria-label="服务分流"')}</div>${planet()}</section></div></div></div>`
}
function claySites(){
 const w=d.websites
 if(!w)return ''
 const selected=w.sites.filter(x=>x.selected),active=d.active&&!d.dead
 const cards=selected.map(s=>{
  const {state,tone,stamp,speed}=active?siteReading(s):{state:"待连接",tone:"idle",stamp:"",speed:""},ok=['good','redirect'].includes(tone)
  const text=ok&&speed?(tone==='redirect'?'↗ ':'')+speed:state
  const ms=s.result?.Ms||0
  const rank=ms>(d.ui?.Slow||1800)?'bad':ms>(d.ui?.Good||900)?'amber':ms>(d.ui?.Fast||300)?'normal':''
  return btn(`<span class="mark">${siteIcon(s)}</span><span class="serviceName">${esc(s.name)}</span><b class="${s.pending?'testing ':''}${ok?rank:tone==='bad'?'bad':tone==='warn'?'amber':'idle'}">${esc(s.pending&&s.result?.Ms?'上次 '+s.result.Ms+' ms':text)}</b>`,`siteDetail('${s.host}')`,'service',`title="${esc(s.host)} · ${esc(state)} ${esc(speed)} ${esc(stamp)}"`)
 }).join('')
 const extra=selected.length>6
 return clayWrap(`<section class="services"><div class="row"><div class="flex"><h2>常用服务</h2>${btn(artIcon('gear',15)+(w.interval?w.interval+' 秒':'手动'),'siteSettings()','retest','title="管理网站"')}${!d.on&&active?'<small>仅测程序内线路</small>':''}</div><div class="flex">${extra?btn(artIcon('arrow',15),'slideSites(-1)','glyph prev','aria-label="上一组"')+btn(artIcon('arrow',15),'slideSites(1)','glyph','aria-label="下一组"'):''}${btn(artIcon('refresh',15)+(w.running?'检测中':'重新检测'),"send('testSites')",'retest',w.running||!active||!selected.length||d.busy?'disabled':'')}</div></div>${cards?`<div class="grid">${cards}</div>`:btn('选择常用网站','siteSettings()','change')}</section>`)
}
function slideSites(n){const grid=document.querySelector('.clayScope .grid');grid.scrollBy({left:n*(grid.clientWidth+15),behavior:'smooth'})}
function clayHome(hero,parts){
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
 return html+clayWrap(runtimeSummary())
}

function runtimeSummary(){
 const r=d.runtime||{}
 return `<button class="runtimeLine" onclick="runtimeDetails()" aria-label="运行详情">
 <span><i class="${d.dead?'':'online'}"></i>Mihomo ${esc(!d.dead&&r.core||'')} <b>${d.dead?'未运行':'运行中'}</b></span>
 <span>${ico('link',15)} ${d.dead?'—':esc(d.count??0)} <b>连接</b></span>
 <span><svg width="14" height="14" viewBox="0 0 16 16" fill="currentColor" aria-hidden="true"><path d="M1 1h6.4v6.4H1zM8.6 1H15v6.4H8.6zM1 8.6h6.4V15H1zm7.6 0H15V15H8.6z"/></svg>${esc(r.os||'Windows')}</span>
 <span>HiProx ${appVersion} ${ico('right',15)}</span></button>`
}
function runtimeDetails(){
 const r=d.runtime||{}
 const rows=[['应用','HiProx '+appVersion],['内核',d.dead?'未运行':'Mihomo '+(r.core||'')],['混合代理端口',!d.dead&&d.port?'127.0.0.1:'+d.port:'—'],['系统',r.build?r.os+' · Build '+r.build:r.os||'Windows'],['逻辑处理器',r.cpus||'—'],['WebView2',r.web||'—'],['运行权限',d.elevated?'管理员':'普通用户']]
 panel('运行详情',`<dl class="runtimeRows">${rows.map(([k,v])=>`<div><dt>${k}</dt><dd>${esc(v)}</dd></div>`).join('')}</dl><div class="dialog-actions">${btn('查看诊断',"hide();go('diagnostics')",'solid')}</div>`,'runtime')
}
