(() => {
  const filters = {any:'', process:'', host:'', line:'', protocol:''}
  const filterFields = [
    ['process','进程','名称或路径'], ['host','域名 / IP','目标域名或 IP'],
    ['line','线路','节点或策略组'], ['protocol','协议','TCP、UDP 或入口类型']
  ]
  const pageSize = 40
  const view = {route:"all",grouped:false, app:null, sort:'recent', offset:0}
  const stats = {days:1, key:'', metric:'latency', benchId:''}
  let statsRead,statsSequence=0
  let benchRead
  const count = new Intl.NumberFormat('zh-CN')
  const state = () => d?.monitor || {}
  const byId = id => document.getElementById(id)
  let pending = null

  function size(value, rate=false) {
    if (value == null) return '—'
    const units = ['B','KiB','MiB','GiB','TiB','PiB']
    let unit = 0
    while (value >= 1024 && unit < units.length-1) {
      value /= 1024
      unit++
    }
    return `${unit ? value.toFixed(1) : Math.round(value)} ${units[unit]}${rate?'/s':''}`
  }

  function duration(asOf, start) {
    const seconds = Math.max(0,Math.floor((Date.parse(asOf)-Date.parse(start))/1000))
    if (!Number.isFinite(seconds)) return '—'
    if (seconds < 60) return `${seconds} 秒`
    if (seconds < 3600) return `${Math.floor(seconds/60)} 分 ${seconds%60} 秒`
    if (seconds < 86400) return `${Math.floor(seconds/3600)} 小时 ${Math.floor(seconds/60)%60} 分`
    return `${Math.floor(seconds/86400)} 天 ${Math.floor(seconds/3600)%24} 小时`
  }

  function metric(label, value, extra='') {
    return `<div class="monitor-metric"><small>${label}</small><strong>${value}</strong>${extra?`<small>${extra}</small>`:''}</div>`
  }

  const appName = row => row.process || row.path || '未知应用'
  const appKey = row => (row.path || row.process || '').toLowerCase()
  const matches = (filter, values) => values.some(value => (value || '').toLowerCase().includes(filter))
  const activity = row => (row.upRate || 0)+(row.downRate || 0)
  const totalBytes = row => row.up+row.down
  const domain = row => row.host && !/^[\d.]+$/.test(row.host) && !/[\s:\/\[\]]/.test(row.host)

  function summary(rows) {
    const result = {up:0,down:0,upRate:null,downRate:null,partial:false}
    for (const row of rows) {
      result.up += row.up
      result.down += row.down
      for (const key of ['upRate','downRate']) {
        if (row[key] == null) result.partial = true
        else result[key] = (result[key] ?? 0)+row[key]
      }
    }
    if (!rows.length) result.upRate = result.downRate = 0
    return result
  }

  function groups(rows) {
    const apps = new Map()
    for (const row of rows) {
      const key = appKey(row)
      if (!apps.has(key)) apps.set(key,{key,name:appName(row),path:row.path,rows:[]})
      apps.get(key).rows.push(row)
    }
    return [...apps.values()].map(app => ({...app,...summary(app.rows)}))
      .sort((a,b) => (view.sort==='rate'?activity(b)-activity(a):totalBytes(b)-totalBytes(a)) || a.name.localeCompare(b.name))
  }

  function info(value, sub='', tooltip='') {
    return `<b title="${esc(tooltip||value)}">${esc(value)}</b>${sub?`<small title="${esc(sub)}">${esc(sub)}</small>`:''}`
  }

  function trafficCell(row) {
    return `<span>↓ ${size(row.downRate,true)} · ↑ ${size(row.upRate,true)}</span><small>↓ ${size(row.down)} · ↑ ${size(row.up)}${row.partial?' · 部分速率':''}</small>`
  }

  function destination(row) {
    const ip = row.ip || ''
    const address = ip.includes(':') && row.port ? `[${ip}]` : ip
    return address && row.port ? `${address}:${row.port}` : address
  }

  function connectionRow(row, monitor) {
    const target = destination(row)
    const enabled = monitor.fresh && !d.busy
    const protocol = [row.network.toUpperCase(),row.inbound].filter(Boolean).join(' / ')
    return `<tr data-key="${esc(row.id)}">
      <td><button class="link connTargetR" data-monitor="details">${esc(row.host||target||'未知目标')}</button></td>
      <td>${info(appName(row),row.path)}</td>
      <td>${info(row.line||'—',protocol,row.chain)}</td>
      <td>${info(row.rule||'—',row.rulePayload)}</td>
      <td class="monitor-num">${trafficCell(row)}</td>
      <td class="monitor-num">${duration(monitor.asOf,row.start)}</td>
      <td><div class="monitor-row-actions">
        ${domain(row)?`<button class="link" data-monitor="rule" ${enabled?'':'disabled'}>建规则</button>`:''}
        <button class="link monitor-danger" data-monitor="close" ${enabled?'':'disabled'}>关闭</button>
      </div></td>
    </tr>`
  }

  function appRow(app, max) {
    const width = Math.round(100*totalBytes(app)/Math.max(1,max))
    return `<tr data-key="${esc(app.key)}" data-name="${esc(app.name)}">
      <td>${info(app.name,app.path)}</td>
      <td class="monitor-num">${count.format(app.rows.length)}</td>
      <td class="monitor-num">${trafficCell(app)}</td>
      <td><div class="monitor-volume" aria-hidden="true"><span style="width:${width}%"></span></div></td>
      <td><button class="link" data-monitor="app">查看连接</button></td>
    </tr>`
  }

  function connectionContent() {
    const monitor = state()
    const search = Object.fromEntries(Object.entries(filters).map(([key,value])=>[key,value.trim().toLowerCase()]))
    const all = monitor.rows || []
    const rows = all.filter(row =>
      (view.route==="all"||(view.route==="direct"?row.line==="直连":row.line&&row.line!=="直连"&&row.line!=="拦截")) &&
      (view.app==null || view.app.key===appKey(row)) &&
      (!search.any || matches(search.any,[appName(row),row.path,row.host,row.ip,destination(row),row.line,row.chain,row.network,row.inbound])) &&
      matches(search.process,[appName(row),row.path]) &&
      matches(search.host,[row.host,row.ip,destination(row)]) &&
      matches(search.line,[row.line,row.chain]) &&
      matches(search.protocol,[row.network,row.inbound,`${row.network} / ${row.inbound}`]))
    if (!view.grouped) {
      rows.sort((a,b) => (view.sort==='rate'?activity(b)-activity(a):view.sort==='bytes'?totalBytes(b)-totalBytes(a):0)
        || (Date.parse(b.start)||0)-(Date.parse(a.start)||0) || a.id.localeCompare(b.id))
    }
    const items = view.grouped ? groups(rows) : rows
    const max = view.grouped ? items.reduce((value,app)=>Math.max(value,totalBytes(app)),0) : 0
    view.offset = Math.max(0,Math.min(view.offset,Math.ceil(items.length/pageSize)-1))
    const start = view.offset*pageSize
    const visible = items.slice(start,start+pageSize)
    const sums = summary(rows)
    let status = '等待内核连接快照'
    if (!monitor.available) status = '内核未运行'
    else if (monitor.paused) status = monitor.asOf?'已暂停刷新，显示冻结的快照':'已暂停刷新'
    else if (monitor.error) status = monitor.error
    else if (monitor.asOf) status = `${monitor.fresh?'更新于':'快照已过期 · 更新于'} ${new Date(monitor.asOf).toLocaleTimeString('zh-CN')}`
    const head = view.grouped ? ['应用','连接数','当前速率 / 累计流量','相对总量','操作']
      : ['目标','应用','线路 / 协议','命中规则','当前速率 / 累计流量','时长','操作']
    return {
      status,
      warning:monitor.processWarning || '',
      cards:metric('匹配连接',`${count.format(rows.length)} / ${count.format(all.length)}`,view.grouped?`${count.format(items.length)} 个应用`:'')+
        metric('匹配连接速率',`↓ ${size(sums.downRate,true)}`,`↑ ${size(sums.upRate,true)}${sums.partial?' · 部分速率':''}`)+
        metric('匹配连接累计',`↓ ${size(sums.down)}`,`↑ ${size(sums.up)}`)+
        metric('内核运行累计',monitor.asOf?`↓ ${size(monitor.downTotal)}`:'—',monitor.asOf?`↑ ${size(monitor.upTotal)}`:''),
      head:`<tr>${head.map(label=>`<th scope="col">${label}</th>`).join('')}</tr>`,
      rows:visible.map(item=>view.grouped?appRow(item,max):connectionRow(item,monitor)).join('') ||
        `<tr><td class="monitor-empty" colspan="${head.length}">${!monitor.asOf?(!monitor.available?'内核运行后会显示实时连接':'暂无内核连接快照'):all.length?'没有符合条件的连接':'当前没有活动连接'}</td></tr>`,
      pages:items.length?`${count.format(start+1)}–${count.format(start+visible.length)} / ${count.format(items.length)}`:'0',
      last:start+visible.length>=items.length
    }
  }

  function monitorPage() {
    const part = connectionContent()
    renderedGroup = view.grouped
    return `<div class="monitor-page" id="connections">
      <div class="between monitor-title"><div><h1 class="bigtitle" id="monitor-title" tabindex="-1">连接管理器</h1><small id="monitor-status">${esc(part.status)}</small></div>
        <button class="outline" id="monitor-pause" data-monitor="pause" ${d.busy?'disabled':''}>${state().paused?'继续刷新':'暂停刷新'}</button></div>
      <details class="connSummaryR"><summary>连接统计与说明</summary><p class="note monitor-note">只显示当前内核跟踪的连接。暂停刷新不会中断流量。</p><div class="monitor-cards" id="monitor-cards">${part.cards}</div></details>
      <section class="panel monitor-panel">
        <div class="between routeFilterR"><div class="tabsR">${['all','proxy','direct'].map((v,i)=>`<button data-monitor="route-${v}" aria-pressed="${view.route===v}" class="${view.route===v?'active':''}">${['全部','仅代理','直连'][i]}</button>`).join('')}</div><div class="connection-search"><input type="search" aria-label="搜索连接" placeholder="搜索应用、域名、IP、线路或协议" data-monitor-filter="any" value="${esc(filters.any)}"></div></div>
        <details class="connection-options" ${filterFields.some(([key])=>filters[key])?'open':''}><summary>精确筛选</summary><div class="monitor-filters">${filterFields.map(([key,label,placeholder])=>`<label>${label}<input type="search" data-monitor-filter="${key}" autocomplete="off" placeholder="${placeholder}" value="${esc(filters[key])}"></label>`).join('')}</div>
        </details><div class="monitor-toolbar">
          <div class="seg" role="group" aria-label="连接视图">
            <button data-monitor="rows" class="${view.grouped?'':'active'}" aria-pressed="${!view.grouped}">连接明细</button>
            <button data-monitor="groups" class="${view.grouped?'active':''}" aria-pressed="${view.grouped}">按应用汇总</button></div>
          <label>排序 <select id="monitor-sort">
            <option value="recent" ${view.sort==='recent'?'selected':''}>最近连接 / 应用总量</option>
            <option value="rate" ${view.sort==='rate'?'selected':''}>速率从高到低</option>
            <option value="bytes" ${view.sort==='bytes'?'selected':''}>总量从高到低</option>
          </select></label>
          <button class="link" data-monitor="reset">清除筛选</button>
          <button class="outline" id="monitor-app-filter" data-monitor="clearApp" ${view.app?'':'hidden'}>${view.app?`${esc(view.app.name)} ×`:''}</button>
        </div>
        <p id="monitor-process-warning" class="monitor-warning" ${part.warning?'':'hidden'}>${esc(part.warning)}</p>
        <div class="monitor-scroll" tabindex="0" role="region" aria-label="活动连接表">
          <table class="monitor-table"><thead id="monitor-head">${part.head}</thead><tbody id="monitor-body">${part.rows}</tbody></table>
        </div>
        <div class="monitor-toolbar monitor-pager" ${part.last&&!view.offset?'hidden':''}><button class="outline" data-monitor="prev" ${view.offset?'':'disabled'}>上一页</button>
          <small id="monitor-pages">${part.pages}</small><button class="outline" data-monitor="next" ${part.last?'disabled':''}>下一页</button></div>
      </section>
    </div>`
  }

  // Reuse row nodes so a focused action stays associated with the same connection.
  function updateRows(body, html) {
    const next = document.createElement('tbody')
    next.innerHTML = html
    const old = new Map([...body.children].map(row=>[row.dataset.key,row]))
    const focus = body.contains(document.activeElement) ? document.activeElement : null
    for (const [index, row] of [...next.children].entries()) {
      const key = row.dataset.key
      const existing = old.get(key)
      if (existing) {
        sync(existing,row)
        if (body.children[index]!==existing) body.insertBefore(existing,body.children[index]||null)
      } else body.insertBefore(row,body.children[index]||null)
      old.delete(key)
    }
    for (const row of old.values()) row.remove()
    if (focus?.isConnected && !focus.disabled && focus!==document.activeElement) focus.focus({preventScroll:true})
  }

  let renderedGroup = null
  function refreshConnections(root) {
    const monitor = state()
    const part = connectionContent()
    byId('monitor-status').textContent = part.status
    const warning = byId('monitor-process-warning')
    warning.textContent = part.warning
    warning.hidden = !part.warning
    const pause = byId('monitor-pause')
    pause.disabled = !!d.busy
    pause.textContent = monitor.paused?'继续刷新':'暂停刷新'
    byId('monitor-cards').innerHTML = part.cards
    const body = byId('monitor-body')
    if (!byId('monitor-head').children.length || renderedGroup!==view.grouped) {
      byId('monitor-head').innerHTML = part.head
      body.replaceChildren()
    }
    renderedGroup = view.grouped
    updateRows(body,part.rows)
    for (const [action,selected] of [['rows',!view.grouped],['groups',view.grouped]]) {
      const button = root.querySelector(`[data-monitor="${action}"]`)
      button.classList.toggle('active',selected)
      button.setAttribute('aria-pressed',selected)
    }
    const app = byId('monitor-app-filter')
    app.hidden = view.app==null
    app.textContent = view.app ? `${view.app.name} ×` : ''
    byId('monitor-pages').textContent = part.pages
    root.querySelector('[data-monitor="prev"]').disabled = view.offset===0
    root.querySelector('[data-monitor="next"]').disabled = part.last
    root.querySelector('.monitor-pager').hidden = part.last&&!view.offset
  }

  const fmtRange = days => days===1?'24 小时':`${days} 天`
  const utc = seconds => new Date(seconds*1000).toISOString().slice(5,16).replace('T',' ')
  const latency = value => value==null?'—':`${Math.round(value)} ms`
  const percent = (ok,total) => total?`${(100*ok/total).toFixed(1)}%`:'—'
  const currentStats = data => data && data.days===stats.days && data.key===stats.key

  function resetStatsRead() {
    clearTimeout(statsRead?.timer)
    statsRead = null
  }

  function statsReadContent(timedOut) {
    if (!timedOut) return '<p class="monitor-empty monitor-loading" role="status">正在读取质量统计…</p>'
    return '<p class="monitor-warning" role="status">读取质量统计超时。</p>'+
      '<button type="button" class="outline" data-monitor="retryStats">重试读取</button>'
  }

  function startStatsRead() {
    resetStatsRead()
    const request = statsRead = {serial:++statsSequence}
    request.timer = setTimeout(()=>{
      if (statsRead!==request || page!=='stats') return
      request.timedOut = true
      refreshStats()
    },localReadTimeout)
    send('monitorStats',{days:stats.days,key:stats.key,request:request.serial})
  }

  function lineOptions(data) {
    const lines = data?.lines || []
    const names = new Map()
    for (const line of lines) names.set(line.name,(names.get(line.name)||0)+1)
    const options = lines.map(({name,key})=>new Option(names.get(name)>1?`${name} · ${key.slice(0,8)}`:name,key))
    if (stats.key && !lines.some(line=>line.key===stats.key))
      options.push(new Option(`已无保留样本 · ${stats.key.slice(0,8)}`,stats.key))
    return [new Option('全部线路',''),...options]
  }

  let qualityTab=false,flowDays=7
  window.setStatsView=(quality,days=flowDays)=>{
    qualityTab=quality;flowDays=days;render()
  }
  function trafficView(){
    const now=new Date();now.setHours(0,0,0,0)
    now.setDate(now.getDate()-flowDays+1)
    const first=now.getTime(),bins=Array.from({length:flowDays===1?8:flowDays===7?7:10},()=>[0,0,false])
    let down=0,up=0
    for(const [stamp,dn,ul] of state().traffic||[]){
      const t=new Date(stamp*1000)
      if(+t<first||+t>Date.now())continue
      const day=Math.round((t.setHours(0,0,0,0)-first)/86400000)
      const i=flowDays===1?Math.floor(new Date(stamp*1000).getHours()/3):Math.floor(day/(flowDays===7?1:3))
      if(!bins[i])continue
      bins[i][0]+=dn;bins[i][1]+=ul;bins[i][2]=true;down+=dn;up+=ul
    }
    const peak=Math.max(1,...bins.flatMap(([a,b])=>[a,b]))
    const breakdown=(title,key)=>{
      const groups=new Map()
      for(const row of state().rows||[]){
        const label=key(row)||'未识别'
        groups.set(label,(groups.get(label)||0)+totalBytes(row))
      }
      const top=[...groups].sort((a,b)=>b[1]-a[1]).slice(0,5)
      const total=[...groups.values()].reduce((a,b)=>a+b,0)
      const colors=['#298665','#5980d3','#efa94f','#977acb','#67b7b5']
      let offset=0
      const stops=top.map(([,n],i)=>colors[i]+' '+offset+'% '+(offset+=total?100*n/total:0)+'%')
      const ring=key===appName&&total?`<div class="donutR" style="background:conic-gradient(${stops.join(',')},var(--rule51) 0)"><b>${size(total)}</b></div>`:''
      return `<section class="panel"><h2>${title}</h2>${ring}${top.map(([name,n],i)=>`<div class="between flowEntry"><span>${ring?'<i style="color:'+colors[i]+'">● </i>':''}${esc(name)}</span><b>${size(n)}</b></div>`).join('')||'<small>暂无活动连接</small>'}</section>`
    }
    return `<div class="monitor-cards">${[['总流量',down+up],['↓ 下载',down],['↑ 上传',up]].map(([label,n])=>metric(label,bins.some(b=>b[2])?size(n):'—','')).join('')}</div>
      <section class="panel"><div class="between"><h2>流量趋势</h2><small><b style="color:var(--greenR)">● 下载</b>　<span style="color:#688ae1">● 上传</span></small></div><div class="barsR">${bins.map(([dn,ul,known],i)=>{
       const label=flowDays===1?String(3*i).padStart(2,'0')+' 时':flowDays===7?(i===6?'今天':(6-i)+' 天前'):(i*3+1)+'–'+(i*3+3)+' 日'
       return `<button type="button" title="${label}" onclick="this.closest('section').querySelector('output').textContent=this.getAttribute('aria-label')" aria-label="${label} · ${known?'下载 '+size(dn)+' · 上传 '+size(ul):'无记录'}"><i style="height:${dn/peak*79}%"></i><i style="height:${ul/peak*79}%"></i><small>${known?'':'— '}${label}</small></button>`
      }).join('')}</div><output>仅统计本次客户端运行期间的流量 · 横线表示无记录 · 点击柱状图查看明细</output></section>
      <div class="splitR">${breakdown('活动连接 · 应用分布',appName)}${breakdown('活动连接 · 线路流量',r=>r.line)}</div>`
  }
  function statsPage(){
    const tabs='<div class="between statsNavR"><div class="tabsR">'+['流量','线路质量'].map((label,i)=>btn(label,'setStatsView('+!!i+')',qualityTab===!!i?'active':'')).join('')+'</div>'+(qualityTab?'':'<div class="tabsR">'+[1,7,30].map(n=>btn(n===1?'今日':'近 '+n+' 天','setStatsView(false,'+n+')',flowDays===n?'active':'')).join('')+'</div>')+'</div>'
    return tabs+(qualityTab?qualityStatsPage():'<div id="trafficR">'+trafficView()+'</div>')
  }
  function qualityStatsPage() {
    const data = state().stats
    const options = lineOptions(data).map(option=>{
      option.defaultSelected = option.value===stats.key
      return option.outerHTML
    }).join('')
    return `<div class="monitor-page" id="stats">
      <div class="between monitor-title"><div><h1 class="bigtitle">线路质量统计</h1><small>后台探测与主动测速趋势</small></div></div>
      <section class="panel monitor-panel" id="monitor-bench">${benchStats()}</section>
      <div class="panel monitor-panel monitor-toolbar">
        <label>统计窗口 <select id="monitor-days">${[1,7,30].map(days=>`<option value="${days}" ${stats.days===days?'selected':''}>${fmtRange(days)}</option>`).join('')}</select></label>
        <label>统计线路 <select id="monitor-stat-line" data-catalog="${data?.catalog??''}">${options}</select></label>
        <small>按 UTC 分桶 · 当前时段仍在累计</small>
      </div>
      <div id="monitor-quality">${currentStats(data)&&!statsRead?qualityContent(data):statsReadContent(statsRead?.timedOut)}</div>
    </div>`
  }

  function benchStats(){
    if(!d.speed)return '<h2>主动测速历史</h2><p class="note">当前宿主未提供测速历史。</p>'
    const loaded=benchRead?.generation===d.generation?benchRead:null
    const snapshot=d.speed.history||[]
    const history=snapshot.length?snapshot:loaded?.history||[]
    const idsToRead=benchRouteIds()
    const ids=[...new Set(history.map(row=>row.id).filter(Boolean))]
    if(stats.benchId&&!ids.includes(stats.benchId))stats.benchId=''
    return `<div class="between"><h2>主动测速历史</h2><label>测速线路 <select id="monitor-bench-line">
      <option value="">${snapshot.length?'全部线路':'已读取的主备线路'}</option>${ids.map(id=>`<option value="${esc(id)}" ${id===stats.benchId?'selected':''}>${esc(node(id)?.name||'历史线路')} · ${esc(id.slice(0,8))}</option>`).join('')}
      </select></label></div>
      <p class="note">最多展示最近 30 个有记录的日期。多条线路按每日已记录的指标取平均；无记录的指标留空。</p>
      ${!snapshot.length&&idsToRead.length?`<button type="button" class="outline" data-monitor="readBench" ${d.dead||d.busy||speedHistoryRead?'disabled':''}>读取当前主备历史</button>`:''}
      <small role="status">${!snapshot.length?esc(loaded?.message):''}</small>
      ${dailyBenchHistory(stats.benchId?history.filter(row=>row.id===stats.benchId):history)}`
  }

  function benchRouteIds(){
    return [...new Set([d.active,d.preferred,d.secondary,...(d.backups||[])])].filter(id=>node(id)).slice(0,8)
  }

  function readBenchStats(){
    const ids=benchRouteIds()
    if(!ids.length||d.busy||d.dead||speedHistoryRead)return
    const request=benchRead={generation:d.generation,scope:ids.join(),message:'正在读取测速历史…',
      history:benchRead?.generation===d.generation?benchRead?.history:[]}
    readSpeedHistory(ids,(history,error)=>{
      if(benchRead!==request)return
      if(!error)request.history=history
      request.message=error||(history.length?'已读取请求时的主备线路。':'这些线路暂无主动测速历史。')
      if(page==='stats')refreshBenchStats()
    })
    refreshBenchStats()
  }

  function trend(points) {
    const good = points.filter(point=>point.ok>0)
    if (!good.length) return '<p class="monitor-empty">此窗口内没有成功样本，无法绘制延迟趋势。</p>'
    const hi = Math.max(10,Math.ceil(Math.max(...good.map(point=>point.max))/10)*10)
    const x = i => 58+i*716/Math.max(1,points.length-1)
    const y = ms => 148-125*ms/hi
    const path = points.map((point,i)=>point.ok?`${i>0&&points[i-1].ok?'L':'M'}${x(i)} ${y(point.sum/point.ok)}`:'').join(' ')
    return `<svg viewBox="0 0 800 176" class="monitor-trend" role="img" aria-label="成功探测平均延迟折线，各时间桶最低与最高延迟用竖线表示">
      ${[hi,hi/2,0].map(ms=>`<line class="monitor-gridline" x1="54" x2="778" y1="${y(ms)}" y2="${y(ms)}"/><text x="48" y="${y(ms)+4}" text-anchor="end">${ms}</text>`).join('')}
      <text x="48" y="13" text-anchor="end">ms</text>
      ${points.map((point,i)=>point.ok?`<line class="monitor-range" x1="${x(i)}" x2="${x(i)}" y1="${y(point.min)}" y2="${y(point.max)}"/>`:'').join('')}
      <path class="monitor-mean" d="${path}"/>
      ${points.map((point,i)=>point.ok?`<circle class="monitor-dot" cx="${x(i)}" cy="${y(point.sum/point.ok)}" r="4"><title>${utc(point.time)} UTC · 平均 ${latency(point.sum/point.ok)} · ${point.min}–${point.max} ms</title></circle>`:'').join('')}
      <text x="54" y="170">${utc(points[0].time)}</text><text x="778" y="170" text-anchor="end">${utc(points.at(-1).time)} UTC</text>
    </svg>`
  }

  function heatLevel(point) {
    if (!point.total) return 'none'
    if (!point.ok) return 'failed'
    if (stats.metric==='success') {
      const ratio = point.ok/point.total
      return ratio===1?'good':ratio>=.95?'fair':ratio>=.8?'warm':'slow'
    }
    const ms = point.sum/point.ok
    const {Fast,Good,Slow}=latencyThresholds()
    return ms<=Fast?'good':ms<=Good?'fair':ms<=Slow?'warm':'slow'
  }

  function heat(points,hours) {
    const legend = stats.metric==='success'
      ? ['100%','95%–<100%','80%–<95%','>0%–<80%']
      : ['快','良好','一般','较慢']
    const columns = hours===1?12:hours===6?4:10
    const labels = [...legend,'全部失败','无探测']
    const levels = ['good','fair','warm','slow','failed','none']
    return `<div class="monitor-heat" style="--monitor-columns:${columns}" role="list" aria-label="按时间顺序排列的质量热力图">
      ${points.map((point,i)=>{
        const start = utc(point.time)
        const label = `${start} UTC 起 · ${hours} 小时${i===points.length-1?'（进行中）':''} · ${point.total?`成功 ${point.ok}/${point.total}（${percent(point.ok,point.total)}） · 平均 ${latency(point.ok?point.sum/point.ok:null)}`:'无探测'}`
        const text = hours===1?start.slice(-5):hours===6?(i===0||start.endsWith('00:00')?start:start.slice(-5)):start.slice(0,5)
        return `<div class="monitor-heat-cell monitor-${heatLevel(point)}" role="listitem" aria-label="${esc(label)}" title="${esc(label)}">${text}</div>`
      }).join('')}
    </div><div class="monitor-legend">${labels.map((label,i)=>`<span><i class="monitor-${levels[i]}"></i>${esc(label)}</span>`).join('')}</div>`
  }

  function stableLines(){
    const best=(d.lines||[]).filter(x=>!x.excluded&&!x.info&&Number.isFinite(x.score)&&x.history?.length>=3)
      .sort((a,b)=>b.score-a.score).slice(0,5)
    if(!best.length)return ''
    return `<section class="panel monitor-panel"><div class="between"><h2>线路稳定性</h2><small>近 7 个 UTC 日评分 · 至少 3 个近期样本</small></div>
      <ol class="stable-lines">${best.map(x=>`<li><span>${esc(x.name)}</span><meter min="0" max="100" value="${x.score}"></meter><strong>${x.score} 分</strong></li>`).join('')}</ol></section>`
  }
  function qualityContent(data) {
    const points = data.points
    const total = points.reduce((n,point)=>n+point.total,0)
    const ok = points.reduce((n,point)=>n+point.ok,0)
    const sum = points.reduce((n,point)=>n+point.sum,0)
    const good = points.filter(point=>point.ok>0)
    if(!total&&!data.error)return `<section class="panel monitor-panel"><h2>等待线路样本</h2><p>当前时间范围内没有探测记录。连接线路后将自动生成趋势与热力图，也可以切换时间范围。</p></section>`
    const worst=points.filter(p=>p.total>p.ok).sort((a,b)=>(b.total-b.ok)-(a.total-a.ok))[0]
    const limits = ok?`${Math.min(...good.map(point=>point.min))}–${Math.max(...good.map(point=>point.max))} ms`:'—'
    return `${data.error?`<p class="monitor-warning" role="status">${esc(data.error)}</p>`:''}
      <div class="monitor-cards">${metric('探测样本',count.format(total),`失败 ${count.format(total-ok)} 次`)}
      ${metric('成功率',percent(ok,total),`成功 ${count.format(ok)} 次`)}
      ${metric('平均延迟',latency(ok?sum/ok:null))}${metric('最低 – 最高延迟',limits)}</div>
      <section class="panel monitor-panel"><div class="between"><h2>延迟趋势</h2><small>每点 ${data.hours} 小时 · 仅成功样本</small></div>${trend(points)}${worst?`<p class="monitor-warning">失败最多的时段从 ${esc(utc(worst.time))} UTC 开始，${worst.total} 次探测中有 ${worst.total-worst.ok} 次失败。</p>`:''}</section>
      ${data.key?'':stableLines()}
      <section class="panel monitor-panel"><div class="between"><h2>质量热力图</h2><div class="seg" role="group" aria-label="热力图指标">
        <button data-monitor="heatLatency" class="${stats.metric==='latency'?'active':''}" aria-pressed="${stats.metric==='latency'}">平均延迟</button>
        <button data-monitor="heatSuccess" class="${stats.metric==='success'?'active':''}" aria-pressed="${stats.metric==='success'}">成功率</button></div></div>
        <p class="note">${fmtRange(data.days)} · 从左到右、由上至下 · 每格 ${data.hours} 小时（UTC）</p>${heat(points,data.hours)}</section>
      <p>中位数 ${data.p50?"≤ "+data.p50+" ms":"—"}　 P95 ${data.p95?"≤ "+data.p95+" ms":"—"}　 时段内抖动 ${data.jitter==null?"—":data.jitter+" ms"}</p><p class="note">分位数为延迟分档上界。单线路抖动按同一时段内相邻成功探测的耗时差均值计算。未探测的时段不计入成功率；跨线路成功率和平均延迟按探测样本计算。保留最多 30 个 UTC 日的聚合质量数据。</p>`
  }

  function refreshBenchStats(){
    const bench=byId('monitor-bench')
    const nextBench=document.createElement('section')
    nextBench.id='monitor-bench';nextBench.className='panel monitor-panel';nextBench.innerHTML=benchStats()
    if(bench.querySelector?.('details[open]'))nextBench.querySelector('details')?.setAttribute('open','')
    const benchSelect=bench.querySelector?.('select'),newBenchSelect=nextBench.querySelector?.('select')
    if(benchSelect&&newBenchSelect&&!benchSelect.isEqualNode(newBenchSelect)){
      benchSelect.replaceChildren(...newBenchSelect.options)
      benchSelect.value=stats.benchId
    }
    sync(bench,nextBench)
  }

  function refreshStats() {
    const select = byId('monitor-stat-line')
    if (!select) return
    const scope=d.speed&&!d.speed.history?.length?benchRouteIds().join():''
    if(scope&&!d.dead&&!d.busy&&!speedHistoryRead&&(benchRead?.generation!==d.generation||benchRead?.scope!==scope))readBenchStats()
    else refreshBenchStats()
    const data = state().stats
    if (data && select.dataset.catalog!==String(data.catalog)) {
      select.replaceChildren(...lineOptions(data))
      select.value = stats.key
      select.dataset.catalog = data.catalog
    }
    const quality = byId('monitor-quality')
    if (!d.busy && currentStats(data) && statsRead?.timer && !statsRead.timedOut && data.request===statsRead.serial) resetStatsRead()
    if (!d.busy && (statsRead ? !statsRead.timer : !currentStats(data))) startStatsRead()
    if (statsRead || !currentStats(data)) {
      const status = statsRead?.timedOut?'timeout':'loading'
      if (quality.dataset.readStatus!==status) quality.innerHTML = statsReadContent(status==='timeout')
      quality.dataset.readStatus = status
      const retry = quality.querySelector('[data-monitor="retryStats"]')
      if (retry) retry.disabled = !!d.busy
      return
    }
    delete quality.dataset.readStatus
    const temp = document.createElement('div')
    temp.id = quality.id
    temp.innerHTML = qualityContent(data)
    sync(quality,temp)
  }

  function monitorRefresh() {
    if(page==='stats'&&!qualityTab&&byId('trafficR'))sync(byId('trafficR'),Object.assign(document.createElement('div'),{id:'trafficR',innerHTML:trafficView()}))
    else if (page==='stats') refreshStats()
    else if (page==='connections') {
      const connections = byId('connections')
      if (connections) refreshConnections(connections)
    }
  }

  function openAction(action,row) {
    if (!state().fresh || d.busy) return toast('连接快照暂不可操作，请稍候')
    pending = {action,id:row.id,epoch:state().epoch,generation:d.generation}
    const target = esc(row.host||destination(row)||'未知目标')
    const app = esc(appName(row))
    if (action==='close') {
      panel('关闭单条连接',`<p><b>${target}</b> · ${app}</p><p>确认后，这条连接将被断开。应用仍可重新连接。</p>`,'monitorClose',
        `${btn('取消','hide()','outline','id="monitorCancel"')}<button type="button" class="solid dialog-danger" data-monitor="confirm">确认关闭</button>`)
      $('monitorCancel').focus()
      return
    }
    panel('从连接创建规则',`<p><b>${target}</b> · ${app}</p>
      <label for="monitor-rule-type">匹配方式</label><select id="monitor-rule-type"><option value="DOMAIN">完整域名</option><option value="DOMAIN-SUFFIX">该域名及其子域名</option>${row.process?.toLowerCase().endsWith(".exe")?`<option value="PROCESS-NAME">应用 · ${esc(row.process)}</option>`:""}</select>
      <label for="monitor-rule-action">分流动作</label><select id="monitor-rule-action"><option value="MAIN">主线路</option><option value="DIRECT">直连</option><option value="REJECT">拦截</option></select>
      <p>规则将插入自定义规则首位，本地和局域网直连仍优先。${(d.global||d.direct)?'切回规则模式后生效。':'新配置验证通过后生效，已有连接可能需要重连。'}${d.tun&&!d.global&&!d.direct?' TUN 会短暂中断。':''}</p>`,'monitorRule',
      `${btn('取消','hide()')}<button type="button" class="solid" data-monitor="confirm">创建规则</button>`)
  }

  function confirmAction() {
    if (!pending || d.busy) return
    const close = pending.action==='close'
    if (activeDialog!==(close?'monitorClose':'monitorRule')) return
    if (pending.generation!==d.generation || pending.epoch!==state().epoch ||
        !state().fresh || !state().rows.some(row=>row.id===pending.id)) {
      pending = null
      hide()
      return toast('该连接已结束或快照已变化，请重新选择')
    }
    const {id,epoch} = pending
    const args = close ? {id,epoch,confirmed:true}
      : {id,epoch,type:byId('monitor-rule-type').value,action:byId('monitor-rule-action').value}
    pending = null
    hide()
    send(close?'monitorClose':'monitorRule',args)
  }

  document.addEventListener('input',event=>{
    if (!event.target.closest('#connections [data-monitor-filter]')) return
    filters[event.target.dataset.monitorFilter] = event.target.value
    view.offset = 0
    monitorRefresh()
  })

  document.addEventListener('change',event=>{
    const {id,value} = event.target
    if (id==='monitor-sort') {
      view.sort = value
      view.offset = 0
    } else if(id==='monitor-bench-line') {
      stats.benchId=value
    } else if (id==='monitor-days' || id==='monitor-stat-line') {
      if (Number(byId('monitor-days').value)===stats.days && byId('monitor-stat-line').value===stats.key) return
      stats.days = Number(byId('monitor-days').value)
      stats.key = byId('monitor-stat-line').value
      resetStatsRead()
      statsRead = {}
    } else return
    monitorRefresh()
  })

  document.addEventListener('click',event=>{
    const control = event.target.closest('button[data-monitor]')
    if (!control || control.disabled) return
    const action = control.dataset.monitor
    if(action==='readBench')return readBenchStats()
    if (action==='retryStats') {
      if (page==='stats' && statsRead?.timedOut && !d.busy) {
        startStatsRead()
        refreshStats()
      }
      return
    }
    if (action==='confirm') return confirmAction()
    if (action==='pause') return send('monitorPause',{paused:!state().paused})
    if(action==='details'){
      const row=state().rows?.find(item=>item.id===control.closest('tr')?.dataset.key)
      if(!row)return toast('该连接已结束')
      return panel('连接详情', [['应用',appName(row)],['进程路径',row.path],['目标',row.host],['地址',destination(row)],['线路',row.line],['连接链',row.chain],['协议',row.network],['入口',row.inbound],['命中规则',row.rule],['规则内容',row.rulePayload],['下载',size(row.down)],['上传',size(row.up)]].map(([label,v])=>`<div class="between connInfoR"><small>${label}</small><b>${esc(v||'—')}</b></div>`).join(''),'connectionDetail')
    }
    if(action.startsWith('route-')){
      view.route=action.slice(6);view.offset=0
      render();return
    }
    if (action==='close' || action==='rule') {
      const row = state().rows?.find(item=>item.id===control.closest('tr')?.dataset.key)
      return row ? openAction(action,row) : toast('该连接已结束')
    }
    switch (action) {
      case 'app': {
        const row = control.closest('tr')
        view.app = {key:row.dataset.key,name:row.dataset.name}
        view.grouped = false
        view.offset = 0
        break
      }
      case 'rows': case 'groups':
        view.grouped = action==='groups'
        if (view.grouped) view.app = null
        view.offset = 0
        break
      case 'clearApp': case 'reset':
        view.app = null
        view.offset = 0
        if(action==='reset'){
          view.route='all'
          document.querySelectorAll('[data-monitor^="route-"]').forEach(el=>{el.classList.toggle('active',el.dataset.monitor==='route-all');el.setAttribute('aria-pressed',el.dataset.monitor==='route-all')})
        }
        if (action==='reset') document.querySelectorAll('#connections [data-monitor-filter]').forEach(input=>{
          filters[input.dataset.monitorFilter] = input.value = ''
        })
        break
      case 'prev': view.offset--; break
      case 'next': view.offset++; break
      case 'heatLatency': case 'heatSuccess':
        stats.metric = action==='heatSuccess'?'success':'latency'
        break
      default: return
    }
    monitorRefresh()
  })

  Object.assign(window,{monitorPage,statsPage,monitorRefresh,resetStatsRead})
})()
