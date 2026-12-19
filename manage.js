function subKey(state){
 return JSON.stringify([state?.sources,state?.settings?.Auto,state?.busy,state?.active,state?.backups,state?.webLine,state?.apiLine,state?.dead,
  state?.lines?.filter(x=>!x.excluded).map(x=>[x.id,x.sourceIndex,x.ready,measuredMs(x),measuredSpeed(x)])])
}
function openSource(i){
 onlySelected51=false;sourcePick=i;area=-3;search='';quickFilter='全部';go('lines')
}
function sourceQuality(pool){
 const ready=pool.filter(x=>!d.dead&&x.ready).length
 const delays=pool.map(measuredMs).filter(positive),speeds=pool.map(measuredSpeed).filter(positive)
 const best=(values,format)=>values.length?' · '+format(values):''
 const available=d.dead||!pool.length?'—':Math.round(100*ready/pool.length)+'%'
 return `<dl class="source-quality">
  <div><dt>近期可用率</dt><dd>${available}${d.dead?' · 内核未运行':` · ${ready} / ${pool.length} 候选`}</dd></div>
  <div><dt>实测延迟</dt><dd>${delays.length} 条${best(delays,values=>'最低 '+Math.min(...values)+' ms')}</dd></div>
  <div><dt>实测下载</dt><dd>${speeds.length} 条${best(speeds,values=>'最高 '+speedText(Math.max(...values)))}</dd></div>
 </dl>`
}
function allowance(s){
 const value=s.percent,has=value!=null&&Number.isFinite(value)
 const remain=s.expires?Math.ceil((s.expires*1000-Date.now())/86400000):null
 const alert=d.settings.WarnUsage!==false
 const soon=remain!=null&&remain<=(d.ui?.Days??7),low=has&&value<=(d.ui?.Quota??15)
 const match=/^(.*?)( *\/.*)$/.exec(s.usage||'')
 const left=/^剩余流量 (.+?) ·/.exec(s.usage||'')
 const label=match?match[1]:left?left[1]:has?Math.floor(value)+'%':s.remote?'未提供总额度':'无订阅链接'
 return '<div class="fuelR '+(alert&&(soon||low)?'attention':'')+'" title="'+esc(s.usage||'')+'"><div class="between"><div><strong>'+esc(label)+'</strong> <small>'+esc(match?match[2]:left||has?'剩余':'')+'</small></div><small>'+(remain==null?'':remain<=0?'已到期':'剩余 '+remain+' 天')+'</small></div>'+
 (has?'<div class="railR" role="meter" aria-label="已用流量百分比" aria-valuenow="'+Math.round(100-value)+'"><i style="width:'+Math.min(100,Math.max(0,100-value))+'%"></i></div>':'')+
 (alert&&low?'剩余流量较少':'')+(!match&&!left&&s.usage?'<small>'+esc(s.usage)+'</small>':'')+'</div>'
}
function subs(){
 const empty=!d.sources.length
 const add=btn('添加订阅或节点','addSource()','solid')
 return `${empty?`<section class="hero compact subscription-empty"><span class="subscription-mark">${ico('feed',24)}</span><h2>添加线路来源</h2><p>将配置文件或二维码拖到这里，或点击下方按钮粘贴链接、手动添加。</p><div class="row">${add}</div></section>`:''}
 <div class="feedsR">${d.sources.map((s,i)=>{
 const pool=lines.filter(x=>x.sourceIndex===i&&!x.excluded)
 const uses=id=>!d.dead&&node(id)?.sourceIndex===i
  const roles=[uses(d.active)&&'主线路',(uses(d.webLine)||uses(d.apiLine))&&'服务分流',(d.backups||[]).some(uses)&&'备用'].filter(Boolean)
  return `<section class="feedR src${i%8}"><div class="between"><span class="emblemR">${ico('feed',20)}</span><h2 title="${esc(s.name)}">${esc(s.remark||s.name)}</h2>${btn('编辑',`editRemark(${i})`,'link','aria-label="编辑备注"')}</div>
 ${allowance(s)}
 <div class="between"><details class="feedQualityR"><summary>${pool.length} 条线路</summary><b>${roles.join(' · ')||'最近检测'}</b>${sourceQuality(pool)}</details><small>${!s.remote?'本地节点':!d.settings.Auto||!s.hours?'手动更新':s.hours===24?'每天自动更新':'每 '+s.hours+' 小时更新'}</small></div>
 ${s.error?'<p class="updatefail">更新失败，沿用缓存 · '+esc(s.error)+'</p>':''}
 <div class="between feedLinks">${btn('查看线路',`openSource(${i})`,'link')}<div>${s.remote?btn('分享',`showShare(${i})`,'outline','title="查看与分享"')+btn('更新',`send('updateOne',{index:${i}})`,'outline',d.busy?'disabled':''):''}</div></div>
 <div class="between">${s.remote?btn('下载与请求头',`subscriptionSettings(${i})`,'link'):''}${btn(s.remote?'移除订阅':'移除',`send('remove',{index:${i}})`,'link danger')}</div>
</section>`
 }).join('')}</div>
 ${d.sources.some(s=>s.remote)?`<section class="feedR updatesR"><h2>更新记录</h2>${d.sources.map((s,i)=>s.remote?`<div class="between"><span class="emblemR">${s.error?'!':'✓'}</span><div><b>${esc(s.remark||s.name)} · ${s.error?'更新失败，沿用缓存':'已同步'} ${lines.filter(x=>x.sourceIndex===i).length} 条线路</b><br><small>${esc(s.time||'尚无记录')}</small></div><span>${s.error?'失败':'成功'}</span></div>`:'' ).join('')}</section>`:''}<small>订阅地址与缓存由当前 Windows 账户加密保存。流量和到期信息来自最近一次成功更新。</small>`
}
let prefTab=0
function appUpdateEntry(){
 const label=d.downloading?'检查中…':d.updateReady?(d.legacyBuild?'打开 GitHub 发布页':'安装并重启'):d.updateFailed?'重试更新':d.updateVersion&&!d.legacyBuild?'下载更新':'检查更新'
 const version=typeof d.updateVersion==='string'?d.updateVersion.trim():''
 const status=d.updateStatus||(d.downloading?'正在检查更新…':d.updateFailed&&!d.updateReady?'更新失败，请重试。':
  d.legacyBuild?'从 GitHub Releases 检查新版，发现更新后可打开发布页。':'从 GitHub Releases 检查并下载新版，确认后重启安装。')
 return `<section class="panel app-update-entry" aria-labelledby="appUpdateTitle">
 <div><div class="row" data-release-heading><h2 id="appUpdateTitle">软件更新</h2>${version?`<b class="release-tag">新版 ${esc(version)}</b>`+btn('更新说明','openUpdateNotes()','outline'):''}</div><p>当前版本：HiProx ${releaseVersion} · 安装版</p></div>
 <div class="row">${btn(d.autoUpdates?'启动及每小时检查 ✓':'开启自动检查',"send('toggleUpdates')",'outline',`id="appUpdateAuto" aria-pressed="${!!d.autoUpdates}"`)}
  ${btn('手动下载',"send('appUpdateManual')",'outline','id="appUpdateManual" aria-describedby="appUpdateHelp"')}
  ${btn(label,"send('appUpdatePick')",'solid',`id="appUpdatePick" aria-disabled="${!!d.downloading||appUpdatePending}"`)}</div>
 <div><small role="status">${esc(status)}</small><p id="appUpdateHelp">打开最新正式发布页，自行下载 HiProx-Setup.exe，退出 HiProx 后运行安装包，可升级或修复同版本。</p></div>
 <div class="row">${!d.sources?.length?btn('导入旧版配置','legacyPrompt()','outline'):''}${btn('卸载 HiProx','uninstallPrompt()','link')}</div>
 </section>`
}
function refreshAppUpdateEntry(){
 if(page!=='settings')return
 $('autoReminderR')?.setAttribute('aria-checked',String(!!d.autoUpdates))
 const entry=document.querySelector('.app-update-entry')
 if(!entry)return
 const next=document.createElement('div')
 next.innerHTML=appUpdateEntry()
 sync(entry,next.firstElementChild)
}
function appUpdateFocus(element){
 const id=page==='settings'&&element?.closest?.('.app-update-entry button')?.id
 if(id)return $(id)
}
function supportEntry(){
 if(!supportUrl(d))return ''
 const heart='<svg aria-hidden="true" width="15" height="15" viewBox="0 0 24 24" fill="currentColor"><path d="M12 21 3.6 12.7A5.3 5.3 0 0 1 11 5.2l1 1 1-1a5.3 5.3 0 0 1 7.4 7.5Z"/></svg>'
 return btn(heart+'支持作者','showSupport()','outline support-button','aria-haspopup="dialog"')
}
function setPrefTab(i){
 prefTab=i
 document.querySelectorAll('.prefnav button').forEach((b,j)=>b.setAttribute('aria-pressed',i===j))
 document.querySelectorAll('.prefpane').forEach((b,j)=>b.hidden=i===6?j===6:i!==j)
 document.body.scrollTop=0
}
function searchPrefs(value){
 const q=value.trim().toLowerCase()
 const panes=document.querySelectorAll('.prefpane')
 let first=-1,found=false
 document.querySelectorAll('.prefnav button').forEach((button,i)=>{
  const match=!q||i!==6&&panes[i].textContent.toLowerCase().includes(q)
  button.hidden=!match
  if(match&&first<0)first=i
  if(match&&i===prefTab)found=true
 })
 $('prefEmpty').hidden=first!==-1
 if(first!==-1&&!found)setPrefTab(first)
 panes.forEach((pane,i)=>pane.hidden=first===-1||(prefTab===6?i===6:prefTab!==i))
}
function settings(){
 const p=d.settings
 const link=(label,value,fn)=>btn(`<span>${label}</span><small>${esc(value)} ${ico('right',14)}</small>`,fn,'choice')
 const select=(label,id,opt,val)=>`<div class="between"><label for="${id}">${label}</label><select id="${id}">${options(opt,val)}</select></div>`
 const secs=v=>v?v+' 秒':'仅手动'
 const tabs=[
 ['通用与外观',check('boot','开机启动',d.boot)+`<div class="between"><div>新版本提醒<br><small>启动及每小时检查更新</small></div>${btn('<i></i>',"send('toggleUpdates')",'knobR',`id="autoReminderR" role="switch" aria-checked="${!!d.autoUpdates}" aria-label="新版本提醒"`)}</div>`+check('connect','启动时线路可用则开启系统代理',p.Connect)+`<div class="hint">关闭窗口后继续在系统托盘运行。退出程序时恢复此前由本程序接管的系统代理。启动选项下次启动生效。</div>`],
 ['代理与端口',`<div class="between"><b>${captureLabel()}</b>${btn(d.system?'关闭系统代理':'开启系统代理',"send('power')",'outline',d.dead?'disabled':'')}</div>${modeBar()}<p>路由模式和 TUN 单独确认，切换可能重载内核。请避免多个客户端同时接管系统代理。</p>${localPortEntry()}`],
  ['线路与测速',select('普通节点并发数','parallel',Array.from({length:23},(_,i)=>i+2),p.Parallel||12)+select('普通节点首次探测超时（秒）','timeout',[2,3,4,5,6,7,8],p.TimeoutSeconds||3)+select('主线路检测周期（秒）','interval',[10,15,30,60],p.Interval)+
   link('备用、普通节点与定时下载周期',d.strategy?.DownloadMinutes?`下载每 ${d.strategy.DownloadMinutes} 分钟`:'定时下载关闭','strategyDialog()')+
   (d.speed?link('测速颜色、流量预算与自动候选','配置','speedBudgetPanel()')+`<p id="speed-pref-budget">${speedBudgetSummary()}</p>`:'')+
   '<small>普通节点并发数是延迟检测上限。弱网自动降低，Hysteria2 同时最多探测 2 条，复核最多 2 条，下载逐条进行。增加并发会占用更多资源。保存后新探测生效。</small>'],
 ['稳定性',`<div class="hint">${policyLabel()}。网站响应和出口 IP 变化只提醒。</div>`+link('主线路与备用',shortName(node(d.active)||{name:'等待线路'}),"go('lines')")+link('地区偏好与服务分流',p.Region||'自动选择','routing()')+link('地区、协议与节点排除',(p.Exclude||[]).length+' 项','filters()')+link('自定义规则',d.direct?'直连模式已暂停':d.global?'全局模式已暂停':(d.rules||[]).filter(x=>x.Enabled).length+' 条启用',"go('rules')")],
 ['订阅',check('auto','按各订阅周期自动更新',p.Auto)+check('warn','在订阅页提醒余量不足或即将到期',p.WarnUsage!==false)+`<small>剩余不超过 ${d.ui?.Quota??15}% 或 ${d.ui?.Days??7} 天内到期时提示。缺少数据时不估算。</small>`+link('订阅管理',d.sources.length+' 份来源',"go('subs')")],
 ['出口监测',link('主线路出口',d.mainExit?.period?d.mainExit.period+' 秒':'手动','exitDialog()')+check('notify','连续 3 次出口变化或检测中断时提醒（持续异常只提醒一次）',p.NotifyExit!==false)+link('服务出口监测',secs(d.health.interval),'configureHealth()')+link('网站连通性',secs(d.websites.interval),'siteSettings()')+link('网络诊断与出口历史','查看详情',"go('diagnostics')")+`<small>监测周期在各自面板单独保存。检测将向对应服务发送不带登录信息的请求。</small>`],
 ['高级',`<div class="hint">本地混合端口　${d.port?'127.0.0.1:'+d.port:'未启动'} <br>DNS　${d.tun?'TUN DNS 接管':'未启用 TUN DNS 接管'}</div>`+link('系统 DNS 检查','前往网络诊断',"go('diagnostics')")+link('运行记录','本次启动','logs()')+link('导出加密配置备份','仅当前 Windows 账户',"send('backupConfig')")+`<small>备份包含已保存的订阅、节点缓存和规则，不包含出口历史及系统启动项。仅保存到可信位置。</small>`]
 ]
 const box=(title,body)=>`<article class="prefBoxR"><h2>${title}</h2>${body}</article>`
 const appearanceR=btn('首页组件、主题与迷你窗','customize()','link')+
 `<div class="between"><div>主题<br><small>立即生效 · 仅本机</small></div><div class="tabsR">${['light','dark','system'].map((v,i)=>btn(['浅色','深色','跟随系统'][i],`saveUi({Theme:'${v}'})`,d.ui?.Theme===v?'active':'',`aria-pressed="${d.ui?.Theme===v}"`)).join('')}</div></div>
 <div class="between"><div>线路视图<br><small>切换后立即生效</small></div>${viewR()}</div>`
 const groups=[
 ['通用与外观',box('外观',appearanceR)+box('启动与提醒',btn('检测周期与提醒设置','schedules()','link')+'<small>　新版本提醒立即生效，其余开关修改后请保存。</small>'+tabs[0][1])+box(...tabs[4])+box(...tabs[5])],
 [tabs[1][0],box(...tabs[1])],
 ['智能 DNS',box('智能 DNS',d.smartDns?auditSection():'当前内核未提供智能 DNS 状态')],
 ['线路与测速',box('线路与测速',btn('线路策略','strategyDialog()','link')+tabs[2][1])+box(...tabs[3])],
 ['关于与更新',`<small>HiProx ${appVersion} · Windows x64 · ${esc(runtimeCoreLabel())}</small><div id="updateR">${appUpdateEntry()}</div>${aboutEntry()}<span id="supportEntry">${supportEntry()}</span>`+box('高级',btn('请求与隐私','privacyInfo()')+tabs[6][1]+btn('退出并恢复代理','exitPanel()'))],
 ['备份与恢复',box('备份与恢复',jump('vault','备份与恢复')+'<p>仅当前 Windows 账户可恢复加密备份。</p>')],
 ['全部设置','']
 ]
 return `<h1 hidden>设置</h1><section class="prefsR"><nav class="prefnav">${groups.map(([name],i)=>btn(name,`setPrefTab(${i})`,'',`aria-pressed="${prefTab===i}" ${i===4?'title="软件更新"':''}`)).join('')}<input id="prefSearch" type="search" aria-label="搜索设置" placeholder="搜索设置" oninput="searchPrefs(this.value)"></nav><div class="prefbody"><p id="prefEmpty" role="status" hidden>没有匹配的设置，试试“代理”或“并发”。</p><div class="prefs">${groups.map(([name,body],i)=>`<section class="prefpane" ${(prefTab===6?i!==6:i===prefTab)?'':'hidden'}>${body}</section>`).join('')}</div>
 <div class="between preffoot"><small id="prefNote">保存勾选项和测速参数 · 其他操作单独生效</small>${btn('保存设置','saveSettings()','solid','id="savePrefs" disabled')}</div></div></section>`
}
function saveSettings(){
 if(d.busy)return toast('请等待当前操作完成')
 send('settings',{boot:$('boot').checked,connect:$('connect').checked,auto:$('auto').checked,interval:+$('interval').value,notify:$('notify').checked,warn:$('warn').checked,parallel:+$('parallel').value,timeout:+$('timeout').value})
}
