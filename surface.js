function modeTabs(){
 return '<div class="tabsR">'+['规则','全局','直连'].map((t,i)=>btn(t,i===2?'directMode()':`changeMode(${!!i})`,(d.direct?2:d.global?1:0)===i?'active':'',`aria-pressed="${(d.direct?2:d.global?1:0)===i}"`)).join('')+'</div>'
}
function directMode(){
 if(d.direct)return
 if(page==="rules"&&ruleDirty)return toast("请先保存或撤销规则修改，再切换模式","warning")
 confirmPanel('切换到直连模式？','<p>已接管的请求会直接访问目标，可能暴露本机出口。分流和自定义规则暂停。切换会重载内核，已有连接可能中断。独立节点测速仍经被测代理。</p>','确认直连',yes=>{if(yes)send('global',{enable:false,direct:true})})
}
function controlStrip(){
 const toggle=(t,v,fn,disabled)=>`<div><b>${t}</b>${btn('<i></i>',fn,'knobR',`role="switch" aria-label="${t}" aria-checked="${!!v}" ${disabled?'disabled':''}`)}</div>`
 return `<section class="stripR" title="路由模式">${toggle('系统代理',d.system,"send('power')",d.busy||!d.system&&!usable(node(d.active)))}${toggle('虚拟网卡 TUN',d.tun,'tunDialog()',d.busy||d.dead&&!d.tun)}<div><b>代理模式</b>${modeTabs()}${btn('ⓘ','modeHelp()','link','title="区别说明" aria-label="区别说明"')}</div></section>`
}
function moreR(){
 panel('更多操作',btn('运行记录','hide();logs()','outline block')+btn('调整首页','hide();homeWidgets()','outline block')+btn('主线路出口 IP','hide();exitDialog()','outline block')+btn('服务分流','hide();routing()','outline block')+btn('代理模式说明','hide();modeHelp()','outline block')+btn('退出程序','hide();exitPanel()','outline block'))
}
function viewR(){
 return '<div class="tabsR">'+['list','dense','cards'].map((v,i)=>btn('<span aria-hidden="true">'+['☷','≣','⊞'][i]+'</span> '+['标准列表','紧凑列表','卡片'][i],`send('compact',{enabled:${v==='dense'},view:'${v}'})`,lineView51()===v?'active':'',`aria-pressed="${lineView51()===v}"`)).join('')+'</div>'
}
function actionsR(){
 if(page==='diagnostics')return btn('运行记录','logs()','outline')+btn('时间线',"go('events')",'outline')+btn('工具箱',"go('tools')",'outline')
 if(page==='subs')return btn(ico('refresh',14)+' 更新全部',"send('update')",'outline',!d.busy&&d.sources.some(s=>s.remote)?'':'disabled')+btn('＋ 添加订阅或节点','addSource()','solid')
 if(page==='settings')return btn('迷你窗',`saveUi({Mini:${!d.ui?.Mini}})`,'outline',`aria-pressed="${!!d.ui?.Mini}"`)
 if(page==='lines')return viewR()
 if(page!=='home')return ''
 const a=node(d.active)
 return btn('调整首页','homeWidgets()','outline','title="选择和排列首页组件"')+(a?btn(ico('routes',16)+' 测当前线路',`planR(['${a.id}'],'智能')`,'outline',busySpeed()?'disabled':''):'')+btn('◱',`saveUi({Mini:${!d.ui?.Mini}})`,'iconR',`title="迷你窗" aria-label="迷你窗" aria-pressed="${!!d.ui?.Mini}"`)
}
function controlsR(){
 if(page!=='home'&&page!=='lines')return ''
 return btn(ico('gear',17),'moreR()','iconR','title="更多操作 · 运行记录 · 退出" aria-label="更多操作"')
}
function chipR(x){
 const label=sourceLabel(x)
 return `<span class="tagR src${x.sourceIndex%8} s${x.sourceIndex%6}" title="${esc(label)}">${esc(label)}</span>`
}
function strengthR(x){
 const v=x.success,rank=x.fail||failedDelay(x)||!Number.isFinite(v)||!x.ready?0:v>=97?4:v>=94?3:2
 return `<span class="qualityR q${rank}" title="${Number.isFinite(x.rank)?x.rank+" 分":"未评分"} · ${!positive(measuredSpeed(x))||x.bench?.lowConfidence||x.bench?.failed||![x.rank,x.success,x.jitter].every(Number.isFinite)?"评分依据不完整 · ":""}按近期成功率分档 · ${esc(percentText(v))} · 抖动 ${esc(x.jitter??'—')} ms">${rank?'<span>'+[1,2,3,4].map(i=>`<i style="height:${i*3}px;opacity:${i<=rank?1:.22}"></i>`).join('')+'</span>':''}${['—','','一般','良好','优秀'][rank]}</span>`
}
function commandsR(x){
 if(speedPicking&&page==='lines')return `<small class="checkR">${speedSelection.has(x.id)?'✓ 已选':'选择'}</small>`
 return (x.excluded?'':x.id===d.active?'<small class="onR">使用中</small>':btn(x.ready?'切换':'重测',x.ready?`switch51('${x.id}')`:`send('rescan',{ids:['${x.id}']})`,'switchR',d.busy||busySpeed()||!x.ready&&d.scanning?'disabled':''))+btn('···',`details('${x.id}')`,'iconR',`title="${esc(x.name)} · 更多操作"`)
}
let reverseR=false
function sortR(v){
 reverseR=sort===v&&!reverseR;sort=v
 refreshLineSearch();$('columnsR').innerHTML=columnsR()
}
function columnsR(){
 const h=(t,v)=>btn(t+(v===sort?reverseR?' ↓':' ↑':' ↕'),`sortR('${v}')`,'sortR')
 return h('线路名称','名称')+'<span>订阅</span>'+h('延迟','延迟')+h('下载','速度')+h('稳定性','成功率')+'<span>操作</span>'
}
function statusR(v){
 onlySelected51=false
 if(v==='已排除'){area=-1;quickFilter='全部'}
 else{if(area<0)area=-3;quickFilter=v}
 render()
}
function lineBar(){
 const a=node(d.active)
 return `<div class="linehead stripR"><div><small class="onR">● ${d.on?'当前':'已选'}</small>${a?btn(marker(a.region)+short(a),`details('${a.id}')`,'nameR')+'<b>'+esc(a.ms>0?a.ms+' ms':'—')+'</b>':'暂无线路'}</div><div>${btn(strategyModeLabel(d.strategy?.Mode)+' ﹀','strategyDialog()','link')+btn('备用 '+backups().length+' 条 ›','strategyDialog()','link')+btn('服务分流','routing()','link')+btn(ico('filter',16),'filters()','iconR','title="排除节点"')+btn(ico('gear',16),'lineExtrasR()','iconR','title="测速设置与排序"')}</div></div>`
}
function lineExtrasR(){
 const rows=visibleLines().filter(x=>!x.excluded)
 panel('线路与测速',`<p>${rows.length} 条候选 · ${rows.filter(x=>x.ready&&!d.dead).length} 近期响应 · ${d.scanning?'待测 '+d.remaining:'检测空闲'}</p><p>延迟分档（ms） ${speedColors("latencyColors").join(" / ")}<br>下载分档（MB/s） ${speedColors("downloadColors").join(" / ")}</p><p>全局实时流量 · ${liveTraffic()}</p><p>${policyLabel()}</p><label>排序 <select onchange="sort=this.value;reverseR=false;hide();render()">${options(Object.keys(lineSorts),sort)}</select></label>${btn('检测全部',"hide();send('rescan')",'outline block',d.dead||d.scanning?'disabled':'')+btn('测速设置','speedBudgetPanel()','outline block')+btn('线路策略','strategyDialog()','outline block')+btn('排除节点','filters()','outline block')}${d.preferred||d.missing1?btn('清除备用 1',"hide();send('clearBackup')",'link'):''}${d.secondary||d.missing2?btn('清除备用 2',"hide();send('clearSecond')",'link'):''}`)
}
function linesView(){
 const opts=['全部','收藏','可用','未测速','异常','推荐','高速','低延迟','稳定','已排除']
 return `${lineBar()}<section class="directory"><div class="browser"><div class="findrow">
 <input id="q" aria-label="搜索线路" placeholder="搜索线路、协议…" value="${esc(search)}" oninput="onlySelected51=false;search=this.value;refreshLineSearch()">
 <select aria-label="地区筛选" class="area51" onchange="choose(+this.value)"><option value="-3">全部地区</option>${d.areas.map((r,i)=>`<option value="${i}" ${area===i?'selected':''}>${esc(r)}</option>`).join('')}</select>
 ${sourceMenu()}<select aria-label="状态筛选" onchange="statusR(this.value)">${opts.map(v=>`<option value="${v}" ${(area===-1?'已排除':quickFilter)===v?'selected':''}>${v==='全部'?'全部状态':v}</option>`).join('')}</select>
 ${lineView51()==='cards'?`<select aria-label="排序" onchange="sort=this.value;reverseR=false;list()">${options(Object.keys(lineSorts),sort)}</select>`:''}
 </div>${speedQueueBar()}<div class="cols51" id="columnsR">${columnsR()}</div><div id="list" role="region" aria-label="线路列表" tabindex="0"></div></div></section>`
}
function lineCard(x,compact){
 const picking=speedPicking&&!x.excluded,checked=speedSelection.has(x.id)
 const name=`<b class="node-card-name">${marker(x.region)}<span>${short(x)}</span></b>`
 const info=chipR(x)+(!compact?'<small class="protocolR">'+esc(x.type)+'</small>':'')
 const content=name+info+nodeReadings(x)+strengthR(x)
 const inspect=btn(content,picking?'toggleCardSelection(this)':`details('${x.id}')`,compact?'inspect node-facts':'inspect node-card',`title="${esc(x.name)} · ${esc(sourceLabel(x))} · ${esc(x.type)} · ${esc(nodeRole(x))}" ${picking?'aria-pressed="'+checked+'"':''}`)
 const check=picking?`<input class="speed-select" type="checkbox" aria-label="选择 ${esc(x.name)}" onchange="pickSpeed(this)" ${checked?'checked':''}>`:btn(ico('star',16,x.favorite),`send('favorite',{id:'${x.id}'})`,'star '+(x.favorite?'fav':''),`aria-label="收藏 ${esc(x.name)}" aria-pressed="${!!x.favorite}"`)
 const stage=d.speed?.queue?.running&&d.speed.queue.stages?.[x.id]
 return `<article data-id="${x.id}" class="station ${x.id===d.active?'current':''}${picking&&checked?' speed-picked':''}">${inspect}${check}<span class="actR">${stage?esc(stage):commandsR(x)}</span></article>`
}
let planState
function reviewQueue51(){
 const checked=orderedLines().filter(x=>speedSelection.has(x.id)).map(x=>x.id)
 planR([...new Set([...checked,...speedSelection])],speedMode)
}
function planR(ids,mode='快速',per=2,generation=d.generation){
 if(!ids.length||busySpeed())return
 if(ids.some(id=>!node(id)||node(id).excluded)||generation!==d.generation)return toast('线路已变化，请重新选择','warning')
 const n=ids.length,test=speedModes.indexOf(mode),max=test===1?16:test?5:Infinity,over=n>max
 const budget=d.speed.budgetMiB,limit=Math.min(per*n,Math.max(n,budget))
 const choices=speedModes.map((v,i)=>`<label class="choiceR"><input type="radio" name="method" ${v===mode?'checked':''} onchange="editPlanR('${v}')"><span><b>${['只测延迟','延迟＋下载','深度测速','基准测速'][i]}</b><small>${['只看延迟，适合全部线路','测通后再测下载，建议 8～16 条','加测首次响应和下载，建议 3～5 条','固定 '+esc(baselineSource())+'，建议 3～5 条'][i]}</small></span></label>`)
 const scoped=speedPicking?scopedSpeedIds():null
 const outside=scoped?ids.filter(id=>!scoped.has(id)).length:0
 const actions=btn('取消','hide()','outline')+(over?btn((outside?'列表优先测前 ':'按排序测前 ')+max+' 条',`editPlanR(null,null,${max})`,'outline'):'')+btn(over?'仍测 '+n+' 条':'开始测速','confirmPlanR()','solid',test&&n>d.speed.maxDownloadSelection?'disabled':'')
 panel('测速 · '+n+' 条线路',(outside?`<p class="warnR">筛选内 ${n-outside} 条，筛选外 ${outside} 条。优先选取当前列表，再按勾选顺序补入筛选外线路。</p>`:'')+choices.slice(0,2).join('')+`<details ${test>1?'open':''}><summary>高级方式 · ${test>1?'已选'+mode:'深度与基准'}</summary>${choices.slice(2).join('')}</details>`+(test?`<div class="between perR"><b>每条预算</b><select aria-label="每条预算" onchange="editPlanR(null,+this.value)">${[1,2,5].map((v,i)=>`<option value="${v}" ${per===v?'selected':''}>${['省流','均衡','加量'][i]} · ${v} MiB</option>`).join('')}</select></div>
 <div class="summaryR">下载流量上限 <b>${limit} MiB</b> · ${Math.ceil(n/32)} 批执行<br><small>逐条通过被测线路下载，不切换主线路。协议开销另计。${n>budget?'原预算 '+budget+' MiB 不足，确认后仅本次提高至 '+limit+' MiB。':limit<n*per?'受整组上限限制，每条实际可用额度可能低于所选值。':''}</small></div>
 ${over?'<p class="warnR">'+(n>d.speed.maxDownloadSelection?'请分组，每组最多 '+d.speed.maxDownloadSelection+' 条。':'已超过建议数量。耗时和流量会增加，可能影响视频、游戏或触发测速源限流。建议先测延迟，再选少量线路。')+'</p>':''}
 <details><summary>如何测速？会切换主线路吗？</summary><p>测试文件逐条经对应代理下载，以有效正文和耗时估算速度。不会切换主线。带宽、线路负载和测速源都会影响结果，源限流不等于线路不可用。</p></details>`:'<p>只检测各条线路的代理延迟，不下载测速文件，不切换主线。</p>'),'planR',actions)
 planState={ids,mode,per,generation,budget}
}
function editPlanR(mode,per,n){
 const p=planState
 planR(p.ids.slice(0,n),mode||p.mode,per||p.per,p.generation)
}
function confirmPlanR(){
 const p=planState
 if(activeDialog!=='planR')return
 hide()
 if(p.generation!==d.generation||p.budget!==d.speed.budgetMiB||p.ids.some(id=>!node(id)||node(id).excluded)||busySpeed())return toast('测速状态已变化，请重新确认','warning')
 speedMode=p.mode
 startSpeedQueue(p.mode,p.ids,p.mode!=='快速'&&p.ids.length>p.budget?p.ids.length:0,p.per)
}
function waveR(){return '<svg class="waves" viewBox="0 0 720 190" preserveAspectRatio="none">'+Array.from({length:38},(_,i)=>`<path d="M-5 ${148+i*3} C220 ${245-i*3} 282 ${-70+i*7} 470 ${96+i*3} S680 ${164-i*6} 790 ${8+i*3}" fill="none" stroke="#b8efc7" opacity="${.08+i*.005}" stroke-width=".8"/>`).join('')+'</svg>'}