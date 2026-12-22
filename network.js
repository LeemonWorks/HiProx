function resolverPanel(){
 const z=d.smartDns,p=z.plan
 const status=resolverStatus(z)
 const labels=['国内网站','国外网站','节点域名']
 const choices=labels.map((title,i)=>{
  const row=z.rows.find(r=>r.Server===p.Picks[i]&&r.Group===['国内','国外','节点'][i])
  const state=!p.Enabled?'未启用':!row?'待检测':row.Error?'连续异常 '+row.Failures+' 次':row.Ms+' ms · TLS 通过'
  const encrypted=z.effective?.[i]&&z.effective[i]!==p.Picks[i]
  return `<div class="resolverPair"><span>${title}</span><b>${esc(encrypted?z.effective[i]:p.Enabled?p.Picks[i]||'待优选':'手动配置')}<br><small>${encrypted?'TUN 加密解析 · 关闭后恢复 '+esc(p.Picks[i]):state}</small></b></div>`
 }).join('')
 const results=z.rows.map(r=>`<tr><td>${esc(r.Group)} · ${esc(r.Server)}</td><td>${r.Ms||'—'}</td><td>${r.Connect||'—'}</td><td>${r.Rate}%</td><td>${r.Jitter}</td><td>${esc(r.Error||String(r.Score))}</td></tr>`).join('')
 panel('智能 DNS',`<div class="between"><b>${status}</b><small>${esc(z.status)} ${esc(z.time)}</small></div>
 <section class="dnsChoices">${choices}<div class="resolverPair"><span>局域网</span><b>系统 DNS · 不参与评分</b></div></section>
 <p>只调整 HiProx 的解析设置，网卡 DNS 保持不变。候选未通过验证时保留原配置，切换时可能短暂重连。</p>
 <details><summary>如何验证与切换</summary>定期直连候选 DNS，用百度、GitHub、Microsoft 验证 HTTPS。内核分别复核直连、默认和节点解析器。连续失败 3 次或新候选领先至少 10 分才替换，局域网沿用系统解析。</details>
 <div class="row">${btn(z.running?'优选中…':p.Enabled?'立即优选':'开启并优选','saveResolvers(true)','solid',d.busy||z.running?'disabled':'')}${p.Enabled?btn('关闭并恢复手动设置','saveResolvers(false)','outline',d.busy||z.running?'disabled':''):''}</div>
 ${results?`<details open><summary>检测详情 · 时间单位 ms</summary><div class="resolverGrid"><table><thead><tr><th>服务器</th><th>DNS</th><th>连接</th><th>成功</th><th>抖动</th><th>评分</th></tr></thead><tbody>${results}</tbody></table></div><small>仅验证公开域名解析和 TLS，不保证出口 IP。最近 12 轮统计，首选连续失败 3 次或对手领先至少 10 分才更换。</small></details>`:''}
 <details><summary>高级设置</summary>
 <label>巡检周期（分钟）<input type="number" min="5" max="1440" id="resolverMinutes" value="${p.Minutes}"></label>
 <p>每组最多 6 项，以空格分隔。支持 IP、udp://、tcp://、tls:// 与 HTTPS DoH。</p>
 ${labels.map((title,i)=>`<label>${title}<textarea id="resolver${i}" rows="2">${esc(p.Candidates[i])}</textarea></label>`).join('')}
 <label>国内域名后缀<input id="resolverDomestic" value="${esc(p.Domestic)}"></label>
 ${btn('保存并重新优选','saveResolvers(true)','solid block',d.busy||z.running?'disabled':'')}</details>`,'resolver')
}
function saveResolvers(enabled){
 const minutes=$('resolverMinutes')
 if(enabled&&!minutes.reportValidity())return
 const payload={enabled,minutes:minutes.valueAsNumber,domestic:$('resolverDomestic').value,candidates:[0,1,2].map(i=>$('resolver'+i).value)}
 hide();send('smartDns',payload)
}
function resolverStatus(z){
 return z.running?'优选中':!z.plan.Enabled?'未开启':!z.applied?'已保存 · 待启动':z.verified?'已生效':'已加载 · 待验证'
}
function auditSection(){
 if(!d.smartDns)return ''
 return `<section class="panel auditBox"><div class="between"><h2>智能 DNS</h2>${btn(d.smartDns.plan.Enabled?'检测详情':'设置优选','resolverPanel()','outline')}</div>
 <p class="dnsSummary"><strong class="${d.smartDns.plan.Enabled?(d.smartDns.verified?'ready':'pending'):''}">${resolverStatus(d.smartDns)}</strong><span>${esc(d.smartDns.status)} ${esc(d.smartDns.time)}</span></p>
 <div class="between"><h2>TUN 网络服务</h2><span>${esc(d.tunService||'未安装')}</span></div>
 <p>服务仅负责虚拟网卡转发。安装、更新和卸载时需要 Windows 授权。</p>
 <div class="between">${btn(d.tunService==='未安装'?'安装服务':'修复或更新服务','manageTun(false)','outline',d.busy||d.tun?'disabled':'')}${d.tunService&&d.tunService!=='未安装'?btn('卸载服务','manageTun(true)','outline',d.busy||d.tun?'disabled':''):''}</div>
 ${d.tun?'<p>请先关闭 TUN 再管理服务。</p>':''}
 <div class="between"><h2>连接异常</h2>${btn('修复连接','repairConfirm()','outline',d.busy?'disabled':'')}</div>
 <p>多条线路同时无响应时，先检查节点 DNS 和本机端口。</p>
 <div class="between"><h2>一键诊断</h2>${btn('开始诊断','auditConfirm()','solid',d.busy?'disabled':'')}</div>
 ${d.diagnosis?`<pre>${esc(d.diagnosis)}</pre>`:'<p>检查代理、网站响应和 DNS 泄露风险</p>'}</section>`
}
function manageTun(remove){
 confirmPanel(remove?'卸载网络服务':'安装或更新网络服务',remove?'<p>保留订阅和系统代理。再次开启 TUN 时需要重新授权。</p>':'<p>服务会随 Windows 启动，供当前账户使用。安装服务不会自动开启 TUN。</p>','继续',ok=>{if(ok)send(remove?'tunServiceRemove':'tunServiceInstall')})
}
function repairConfirm(){
 confirmPanel('修复连接',`<p>将重新加载 HiProx，关闭 TUN 和智能 DNS，清除手动 DNS 设置并恢复默认解析。固定端口不可用时改为自动分配。</p><p>保留订阅，不修改网卡 DNS。连接会短暂中断，未使用系统代理的应用可能改为直连。</p>`,'确认修复',ok=>{if(ok)send('repairNetwork')})
}
function auditConfirm(){
 panel('一键网络诊断',`<p>对比系统和内核的解析出口，并检查网站能否访问。仅运行一次，不修改设置。</p><details><summary>检测会访问哪些地址</summary>向 Akamai 的 whoami.akamai.net 查询递归 DNS 出口，通过混合端口访问百度和 GitHub。系统及指定 DNS 对照可能直连。</details>${btn('同意并检测一次',"hide();send('networkAudit',{})",'solid block')}`)
}
document.addEventListener('keydown',e=>{
 if(!d||activeDialog||!e.ctrlKey||!e.shiftKey||e.altKey||e.repeat)return
 const key=e.key.toLowerCase()
 if(key==='d'||key==='l'||key==='n'){
  e.preventDefault();e.stopImmediatePropagation()
  if(key==='d')resolverPanel()
  else go(key==='l'?'lines':'diagnostics')
 }
},true)
