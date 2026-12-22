const menu=[['home','首页','home'],['lines','线路','routes'],['subs','订阅','feed'],['rules','规则','rules'],['connections','连接','link'],['stats','统计','chart'],['diagnostics','诊断','health'],['settings','设置','gear']]
Object.assign(icons,{rules:'M4 4v12q0 3 3 3h13M4 10h15m-3-3 3 3-3 3m1 3 3 3-3 3',link:'M10 7l2-2a5 5 0 0 1 7 7l-2 2M14 17l-2 2a5 5 0 0 1-7-7l2-2M9 15l6-6',chart:'M4 20v-8m7 8V4m7 16V8',search:'M16 16l5 5M18 10a8 8 0 1 1-16 0a8 8 0 1 1 16 0',health:'M2 13h5l3-9 4 16 3-7h5'})
const failLimit=()=>d.strategy?.FailoverFailures??3
const widgets={traffic:'实时流量',sites:'常用网站',mode:'接管模式',health:'出口监测',route:'线路质量',events:'网络事件',usage:'订阅余量',apps:'应用流量'}
const layouts=['sites route mode','health route sites events','traffic sites mode health route events usage apps']
let rates=[],lastRate=0
function appearance(){
 const u=d.ui||{}
 if(document.body.dataset&&typeof setLocale==='function')setLocale(u.Language||'zh')
 if(!document.body.dataset)return
 const b=document.body
 b.dataset.dark=u.Theme==='dark'||(u.Theme!=='light'&&matchMedia('(prefers-color-scheme: dark)').matches)?'yes':'no'
 b.dataset.density=u.Density||'standard';b.dataset.narrow=u.Narrow?'yes':'no'
 const color=u.Color||'#7652da'
 b.style.setProperty('--accent-main',color)
 b.style.setProperty('--accent-preference',color.toLowerCase()==='#7652da'?'#598372':color)
}
function trafficWidget(){
 const max=Math.max(1,...rates.flat())
 return `<section class="panel between traffic"><div><h2>实时流量</h2><p>${liveTraffic()}</p><small>最近 ${rates.length} 次采样 · ${d.dead?'—':d.count??'—'} 个连接</small></div><svg width="54%" style="height:78px;max-height:none" height="78" viewBox="0 0 360 78" preserveAspectRatio="none">${['var(--accent)','#9984ef'].map((c,i)=>`<polyline points="${rates.map((a,k)=>`${360-(rates.length-k-1)*6},${73-68*a[i]/max}`).join(' ')}" fill="none" stroke="${c}" stroke-width="2"/>`).join('')}</svg></section>`
}
function liveTraffic(){
 return `<span class="route-traffic">全局实时流量 <bdi>↓ ${esc(d.dead?'—':d.down||'—')}</bdi> <bdi>↑ ${esc(d.dead?'—':d.up||'—')}</bdi></span>`
}
function composeHome(hero,route){
 const parts={traffic:trafficWidget,sites:websites,mode:modeBar,health:summary,route:()=>route,
 events:()=>`<section class="panel"><div class="between"><h2>网络事件</h2>${btn('时间线',"go('events')",'link')}</div>${(d.log||[]).slice(0,3).map(l=>`<p>${esc(l)}</p>`).join('')||'<small>本次启动尚无记录</small>'}</section>`,
 usage:()=>`<section class="panel"><h2>订阅余量</h2>${d.sources.map(s=>`<p>${esc(s.remark||s.name)}　${esc(s.usage||'未提供')}</p>`).join('')}</section>`,
 apps:()=>{let totals=new Map;for(let r of d.monitor?.rows||[])totals.set(r.process,(totals.get(r.process)||0)+r.up+r.down);return `<section class="panel"><h2>活动连接流量</h2>${[...totals].sort((a,b)=>b[1]-a[1]).slice(0,5).map(([k,v])=>`<p>${esc(k||'未知进程')}　${(v/1048576).toFixed(2)} MB</p>`).join('')||'暂无连接'}</section>`}}
 return clayHome(hero,parts)
}
const jump=(p,t)=>btn(t,`go('${p}')`,'outline')
function extraTabs(){
 return `<div class="row extras">${jump('diagnostics','诊断')}${jump('events','时间线')}${jump('tools','工具箱')}${btn('隐私与请求','privacyInfo()','link')}</div>`
}
function eventsPage(){return extraTabs()+`<section class="panel"><div class="between"><h2>网络事件</h2><input placeholder="筛选事件" id="eventQ" oninput="refreshEvents()"></div><div id="timeline">${eventRows('')}</div></section>`}
function eventRows(q){
 const query=q.trim().toLowerCase()
 return [...(d.log||[]),...(d.health?.history||[]).map(a=>`${a.time}  ${a.host} ${a.kind} ${a.previous||''} → ${a.ip}`)]
  .filter(s=>s.toLowerCase().includes(query)).map(l=>`<p class="log">${esc(l)}</p>`).join('')||
  `<p class="note" role="status">${query?'暂无匹配事件':'本次启动尚无记录'}</p>`
}
function refreshEvents(){if($('eventQ'))$('timeline').innerHTML=eventRows($('eventQ').value)}
function toolsPage(){return extraTabs()+`<section class="panel"><h2>网络工具箱</h2><p>Ctrl + Shift + D 智能 DNS　·　L 线路　·　N 诊断</p>${btn('智能 DNS','resolverPanel()','outline')}<p>系统 DNS 和 IPv4 / IPv6 证书检查通过系统网络直连目标 443 端口，可能暴露真实出口。HTTP 单独通过当前代理检测。只检查自己信任的域名。</p><div class="row"><input id="toolHost" value="example.org">${btn('开始检测',`send('toolCheck',{host:$('toolHost').value})`,'solid')}${btn('导出报告',`send('exportReport')`)}</div><pre>${esc(d.toolsResult||'尚未检测')}</pre>${jump('diagnostics','WebRTC、出口与 DNS 诊断')}</section>`}
function privacyInfo(){
 panel('隐私与网络请求',`<p>本地保存订阅、配置快照和统计。活动连接详情仅驻留内存。导出诊断报告可能包含目标域名和解析地址。</p>
 <details><summary>自动请求</summary><p>内核通过节点访问默认或自定义测速地址。订阅更新访问各自的完整地址。可调整检测周期或关闭订阅更新。</p><p>已选网站只请求首页响应头。服务出口监测访问 claude.ai、api.anthropic.com 和可选 Cloudflare 参照。可在设置中关闭。</p></details>
 <details><summary>手动请求</summary><p>诊断可能访问 Google、Gemini、ChatGPT、Claude 状态页、ipify、Google 和 Cloudflare STUN。工具箱可直接请求指定主机。WebDAV 仅按操作访问配置的地址。主线路出口查询通过该线路访问 www.cloudflare.com，默认仅手动。TUN DNS 使用策略中的解析器。</p></details>`,'privacy',
 btn('网站检测','siteSettings()')+btn('出口检测','configureHealth()'))
}
let recentCommands=[]
function palette(){
 panel('搜索功能和线路 · Ctrl + '+(d.ui?.Shortcut||'K').toUpperCase(),`<input id="cmdQ" placeholder="搜索功能、设置或节点名称…" aria-label="全局搜索" oninput="showCommands()"><div id="commands"></div>`)
 showCommands();$('cmdQ').focus()
}
function rememberCommand(key){
 recentCommands=[key,...recentCommands.filter(x=>x!==key)].slice(0,3)
 hide()
}
function showCommands(){
 const q=$('cmdQ').value.trim().toLowerCase()
 const actions=[
  ['备份与恢复 · 保险库 / 快照 / WebDAV',"go('vault')",'gear'],
  ['质量热力图 · 延迟与成功率',"go('stats');if(page==='stats')setStatsView(true)",'chart'],
  ['应用连接 · 高级筛选与进程规则',"go('connections')",'link'],
  ['网络事件 · 时间线',"go('events')",'clock'],
  ['网络工具箱 · 域名证书检查',"go('tools')",'gear'],
  ['线路策略 · 自动切换 / 保活 / 内核参数 / MTU','strategyDialog()','routes'],
  ['测速颜色 · 自动候选与每日流量预算','speedBudgetPanel()','gear'],
  ['排除设置 · 地区 / 协议 / 重复节点','filters()','routes'],
  ['地区偏好与服务分流','routing()','routes'],
  ['粘贴导入 · 文件 / 二维码 / 从 Clash Verge 导入 / 手动添加','addSource()','feed'],
  ['订阅下载设置 · User-Agent 与请求头',"go('subs')",'feed'],
  ['自定义规则 · 批量 / 模板 / 远程规则集 / 撤销',"go('rules')",'rules'],
  ['网站连通性 · 自定义检测目标','siteSettings()','globe'],
  ['智能 DNS · 自动优选','resolverPanel()','globe'],
  ['深度诊断 · WebRTC / 出口历史 / 速度诊断',"go('diagnostics')",'globe'],
  ['外观与首页 · 主题 / 深色模式 / 快捷键','customize()','gear'],
  ['代理与端口 · 系统代理 / TUN',"go('settings');if(page==='settings')setPrefTab(1)",'gear'],
  ['自动更新与提醒','schedules()','clock'],
  ['运行记录 · 日志','logs()','clock']
 ]
 const group=(title,items)=>items.length?'<div class="cmdTitleR">'+title+'　'+items.length+'</div>'+items.join(''):''
 const entry=([label,fn,k],i)=>btn(ico(k,16)+esc(label)+ico('right',14),'rememberCommand('+i+');'+fn,'cmdR')
 const commands=actions.map(entry)
 const pages=menu.filter(([k,t])=>(k+t).includes(q)).map(([p,t,k])=>btn(ico(k,16)+t+ico('right',14),`hide();go('${p}')`,'cmdR'))
 const matches=lines.filter(x=>!x.excluded&&(x.name+' '+x.type+' '+x.region).toLowerCase().includes(q)).slice(0,12).map(x=>btn(marker(x.region)+short(x)+ico('right',14),`details('${x.id}')`,'cmdR'))
 $('commands').innerHTML=(!q?group('最近使用',recentCommands.map(i=>commands[i])):'')+group('功能',commands.filter((_,i)=>actions[i][0].toLowerCase().includes(q)))+group('页面',pages)+group('线路',matches)||'<p role="status">没有匹配的功能或线路。</p>'
}
document.addEventListener('keydown',e=>{if(d&&!activeDialog&&e.ctrlKey&&e.key.toLowerCase()===(d.ui?.Shortcut||'k')){e.preventDefault();palette()}})
function dropdown(id,label,items,value){return `<label>${label}<select id="${id}">${Object.entries(items).map(([k,v])=>`<option value="${k}" ${k===value?'selected':''}>${v}</option>`).join('')}</select></label>`}
function saveUi(extra,args={}){hide();send('desktop',{ui:{...d.ui,...extra},...args})}
let dragging=''
function homeWidgets(){
 panel('调整首页',`<p>勾选要显示的组件，拖动或点上移调整顺序。</p><div class="row">${['简洁','稳定','专业'].map((x,i)=>btn(x,`layoutList(layouts[${i}])`)).join('')}${btn('恢复默认',"layoutList('route sites mode health')",'link')}</div><div id="layoutList"></div>`, 'dialog',btn('取消','hide()')+btn('保存首页','saveUi(layoutChoice())','solid'))
 layoutList(d.ui?.Layout??'route sites mode health')
}
function layoutChoice(){return {LayoutChosen:true,Layout:[...$('layoutList').querySelectorAll('input:checked')].map(x=>x.id.slice(6)).join(' ')}}
function customize(){
 const u=d.ui||{}
 panel('外观与首页',`<div class="deskForm">${dropdown('Theme','主题',{system:'跟随系统',light:'浅色',dark:'深色'},u.Theme)}${dropdown('Density','密度',{standard:'标准',compact:'紧凑',room:'舒适'},u.Density)}${dropdown('Language','语言',{zh:'简体中文',tw:'繁體中文',en:'English'},u.Language)}
 <label>强调色<input id="Color" type="color" value="${esc(u.Color||'#7652da')}"></label><label>搜索快捷键 Ctrl + <input id="Shortcut" maxlength="1" value="${esc(u.Shortcut||'k')}"></label>
 ${check('Narrow','精简导航',u.Narrow)}${check('Mini','置顶迷你窗',u.Mini)}${check('HideFull','全屏时隐藏迷你窗',u.HideFull!==false)}${check('Private','隐藏迷你窗线路名',u.Private)}${check('TrayRate','托盘悬停显示网速',u.TrayRate)}</div>
 <h3>首页组件 · 拖动排序</h3><div class="row">${['简洁','稳定','专业'].map((x,i)=>btn(x,`layoutList(layouts[${i}])`)).join('')}${btn('恢复默认',"layoutList('route sites mode health')",'link')}</div><div id="layoutList"></div>${btn('保存外观','saveLook()','solid block')}`)
 layoutList(u.Layout??'route sites mode health')
}
function layoutList(v){
 const codes=v.split(' ').filter(k=>Object.hasOwn(widgets,k))
 $('layoutList').innerHTML=[...new Set([...codes,...Object.keys(widgets)])].map(k=>`<div class="between" id="drag${k}" draggable="true" ondragstart="dragging=this.id" ondragover="event.preventDefault()" ondrop="event.preventDefault();if(dragging)this.before($(dragging))">${check('widget'+k,widgets[k],codes.includes(k))}${btn('上移','this.parentElement.previousElementSibling?.before(this.parentElement)','link')}</div>`).join('')
}
function saveLook(){
 const p=Object.fromEntries(['Color','Theme','Density','Language','Shortcut'].map(k=>[k,$(k).value.toLowerCase()]))
 for(let k of ['Mini','HideFull','Private','TrayRate','Narrow'])p[k]=$(k).checked
 Object.assign(p,layoutChoice())
 if(!/^[a-z]$/.test(p.Shortcut))return toast('快捷键请输入一个英文字母')
 saveUi(p)
}
function schedules(){
  const fields=d.speed?.latencyColors?['Quota','Days','History']:['Fast','Good','Slow','Quota','Days','History']
  const labels={Fast:'绿档上限 ms',Good:'蓝档上限 ms',Slow:'橙档上限 ms',Quota:'余量预警 %',Days:'到期预警天数',History:'每站出口历史条数'}
  const values={...d.ui,...latencyThresholds()}
  panel('检测与提醒',`<div class="deskForm">${fields.map(k=>`<label>${labels[k]}<input type="number" id="${k}" value="${esc(values[k])}"></label>`).join('')}</div>
   ${d.speed?.latencyColors?'<p>节点延迟与下载颜色在设置 → 测速中配置。</p>':'<p>默认上限：绿档 150 ms、蓝档 250 ms、橙档 400 ms；绿档内最多 80 ms 为深绿，超过橙档上限为红色。</p>'}
 <h3>远程更新周期 · 小时，0 为手动</h3>${d.sources.map((s,i)=>s.remote?`<label>${esc(s.remark||s.name)}<input type="number" id="hours${i}" value="${s.hours}"></label>`:'').join('')}
 <p>仅在订阅自动更新开启时生效。按网卡和网关识别网络，相同网关可能重合。</p>${dropdown('sceneMode',esc(d.networkLabel),{standard:'默认',metered:'网站至少间隔约一分钟',pause:'暂停自动网站检测'},d.sceneMode)}
  ${btn('保存',`saveSchedules(${!d.speed?.latencyColors})`,'solid block')}`)
}
function saveSchedules(legacyColors=true){
 const fields=['Quota','Days','History',...(legacyColors?['Fast','Good','Slow']:[])]
 saveUi(Object.fromEntries(fields.map(k=>[k,+$(k).value])),{hours:d.sources.map((s,i)=>s.remote?+$('hours'+i).value:0),scene:$('sceneMode').value})
}


