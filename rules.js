const ruleTypes={'PROCESS-NAME':'应用进程','DOMAIN-SUFFIX':'域名后缀',DOMAIN:'完整域名','IP-CIDR':'IPv4 网段','IP-CIDR6':'IPv6 网段'}
const ruleActions={MAIN:'主线路',DIRECT:'直连',REJECT:'拦截'}
const ruleExamples={'PROCESS-NAME':'chrome.exe','DOMAIN-SUFFIX':'example.com',DOMAIN:'api.example.com','IP-CIDR':'192.0.2.0/24','IP-CIDR6':'2001:db8::/32'}
const ruleTemplates=[
 ['Claude','claude.ai anthropic.com'],
 ['ChatGPT','chatgpt.com openai.com oaistatic.com oaiusercontent.com'],
 ['Gemini','gemini.google.com aistudio.google.com generativelanguage.googleapis.com'],
 ['Google','google.com google.com.hk googleapis.com googleusercontent.com gstatic.com google.co.jp'],
 ['GitHub','github.com githubusercontent.com githubassets.com']
]
let editingRules=[],ruleDirty=false,ruleId=0,ruleHost=''
let ruleRequest=null,ruleSaving=null,ruleMatch=null,ruleWarnings=[],ruleListError=''
let ruleSelection=new Set(),ruleUndo=[],ruleDrag=null
function rulesView(){
 const paused=d.global?'<span class="rulebadge rulepending">全局暂停</span>':''
 return `<div class="rulespage"><div class="between rulehead"><div><h1 class="bigtitle">自定义规则</h1><div class="row"><span class="rulebadge${ruleDirty?' rulepending':''}">${ruleDirty?'未应用 · 有未保存修改':'已保存'}</span>${paused}</div></div><div class="row">${btn('添加规则','editRule(-1)','outline')}${btn(d.global||!d.sources.length?'保存规则':'保存并应用',"requestRules('save')",'solid',ruleDirty?'':'disabled')}</div></div>
 <p class="note">本地与局域网地址优先直连。其余流量从上往下匹配，第一条命中即生效，最后再检查内置分流。${d.global?' 全局模式下暂停自定义规则。':!d.sources.length?' 添加订阅后，已保存的规则才会生效。':''}</p>
 <section class="panel rulecheck"><div class="between"><h2>检查匹配</h2><small>不联网、不解析域名${d.global?' · 预览切回规则模式后的匹配':''}</small></div>
 <div class="row rulehost"><input aria-label="检查域名或 IP" id="ruleHost" value="${esc(ruleHost)}" placeholder="输入域名或 IP，例如 api.example.com" oninput="ruleHost=this.value;clearPreview()" onkeydown="if(event.key==='Enter'&&!event.isComposing)requestRules('check')">${btn('检查',"requestRules('check')",'outline')}</div>
 <div id="previewResult" role="status"><div class="rulecompare"><div><b>当前 · 已保存</b><p id="ruleCurrent">${esc(ruleMatch?.current||'—')}</p></div><div><b>草稿</b><p id="ruleDraft">${esc(ruleMatch?.draft||'—')}</p></div></div><p id="ruleCheckStatus" class="rulewarning">${esc(ruleMatch?.error||'')}</p></div></section>
 <section class="panel rulelist"><div class="between rulelisthead"><h2>匹配顺序 <small>${editingRules.filter(ruleEnabled).length} 条启用</small></h2><div class="row">${btn('撤销上一步','undoRuleChange()','link',ruleUndo.length?'':'disabled')}${ruleDirty?btn('放弃全部修改','restoreRules()','link'):''}</div></div>
 <div class="ruletemplates"><small>添加常用规则模板</small><div class="row">${ruleTemplates.map(([name],i)=>btn(name,`openRuleTemplate(${i})`)).join('')}</div></div>
 <div class="row rulebatch" ${editingRules.length?'':'hidden'}><label><input id="ruleSelectAll" type="checkbox" ${editingRules.length?'':'disabled'} ${editingRules.length&&ruleSelection.size===editingRules.length?'checked':''} onchange="selectAllRules(this.checked)"> 全选</label><small id="ruleSelectionCount" aria-live="polite">已选 ${ruleSelection.size} 条</small>
 ${[['启用','enable'],['停用','disable'],['删除','delete']].map(([label,action])=>btn(label,`batchRules('${action}')`,'link',`id="ruleBatch-${action}" ${ruleSelection.size?'':'disabled'}`)).join('')}</div>
 ${editingRules.map(ruleRow).join('')||`<div class="blank">草稿没有自定义规则。${btn('添加第一条规则','editRule(-1)','link')}</div>`}
 <div id="ruleAlerts" role="status">${ruleAlertsView()}</div></section>
 <p class="note">IP 网段仅匹配已知目的 IP，不会为匹配规则额外请求 DNS。更改线路配置可能使已有连接重连。${d.tun?'应用规则会短暂重启 TUN，期间可能直连。':''}</p></div>`
}
function ruleEnabled(r){return r.Enabled!==false}
function ruleRow(r,i){
 const enabled=ruleEnabled(r)
 return `<div class="customrow" ondragover="overRule(event)" ondragleave="leaveRule(event)" ondrop="dropRule(event,${i})">
 <div class="ruleselect"><input id="ruleSelect-${i}" type="checkbox" aria-label="选择第 ${i+1} 条" ${ruleSelection.has(i)?'checked':''} onchange="selectRule(${i},this.checked)"><span class="rulehandle" draggable="true" title="拖动排序，也可使用上移和下移" ondragstart="startRuleDrag(event,${i})" ondragend="endRuleDrag()" aria-hidden="true">⠿</span><span>${i+1}</span></div>
 <div class="rulevalue${enabled?'':' ruleoff'}"><b>${esc(r.Value)}</b><small>${ruleTypes[r.Type]}${enabled?'':' · 已停用'}</small></div><span class="act${r.Action}">${ruleActions[r.Action]}</span>
 <div class="row ruleactions"><label><input type="checkbox" aria-label="启用第 ${i+1} 条" ${enabled?'checked':''} onchange="setRuleEnabled(${i},this.checked)"> 启用</label>${btn('上移',`moveRule(${i},-1,true)`,'link',`id="ruleUp-${i}" ${i?'':'disabled'}`)}${btn('下移',`moveRule(${i},1,true)`,'link',`id="ruleDown-${i}" ${i+1<editingRules.length?'':'disabled'}`)}${btn('编辑',`editRule(${i})`,'link')}${btn('删除',`deleteRule(${i})`,'link')}</div></div>`
}
function sameRules(a,b){
 return a.length===b.length&&a.every((r,i)=>r.Type===b[i].Type&&r.Value===b[i].Value&&r.Action===b[i].Action&&ruleEnabled(r)===ruleEnabled(b[i]))
}
function ruleTarget(r){
 const value=r.Type==='DOMAIN'||r.Type==='DOMAIN-SUFFIX'?r.Value.trim().toLowerCase().replace(/\.$/,''):r.Value
 return `${r.Type},${value}`
}
function ruleNotices(rows,warnings){
 const notices=[...warnings],targets=new Map()
 rows.forEach((r,i)=>{
  const target=ruleTarget(r)
  if(!targets.has(target))targets.set(target,{actions:new Map(),enabled:null})
  const group=targets.get(target),first=group.actions.get(r.Action)
  if(first===undefined)group.actions.set(r.Action,i)
  else notices.push(`重复：第 ${i+1} 条与第 ${first+1} 条的目标和动作相同。`)
  if(!ruleEnabled(r))return
  if(!group.enabled)group.enabled={index:i,action:r.Action}
  else if(group.enabled.action!==r.Action)notices.push(`冲突：第 ${i+1} 条与第 ${group.enabled.index+1} 条的目标相同、动作不同，先命中的规则优先。`)
 })
 return notices
}
function ruleAlertsView(){
 return [...(ruleListError?[ruleListError]:[]),...ruleNotices(editingRules,ruleWarnings)].map(x=>`<p class="rulewarning">${esc(x)}</p>`).join('')
}
function updateRuleMatch(){
 $('ruleCurrent').textContent=ruleMatch?.current||'—'
 $('ruleDraft').textContent=ruleMatch?.draft||'—'
 $('ruleCheckStatus').textContent=ruleMatch?.error||''
}
function clearPreview(){
 if(ruleRequest?.task==='check'){ruleId++;ruleRequest=null}
 ruleMatch=null;updateRuleMatch()
}
function resetRuleTools(){
 endRuleDrag()
 ruleId++;ruleRequest=null;ruleSaving=null;ruleMatch=null;ruleWarnings=[];ruleListError=''
 ruleSelection=new Set();ruleUndo=[]
}
function rulesChanged(){
 ruleDirty=!sameRules(editingRules,d.rules||[])
 endRuleDrag()
 ruleId++;ruleRequest=null;ruleMatch=null;ruleWarnings=[];ruleListError=''
 render()
 if(!d.busy)requestRules('lint')
}
function changeRules(rows,selection=ruleSelection){
 if(sameRules(rows,editingRules))return
 ruleUndo.push({rows:editingRules,selection:new Set(ruleSelection)})
 editingRules=rows;ruleSelection=selection;rulesChanged()
}
function restoreRules(){
 if(d.busy)return toast('请等待当前操作完成')
 changeRules((d.rules||[]).map(x=>({...x})),new Set())
}
function undoRuleChange(){
 if(d.busy)return toast('请等待当前操作完成')
 const previous=ruleUndo.pop()
 if(!previous)return
 editingRules=previous.rows;ruleSelection=previous.selection;rulesChanged()
}
function updateRuleSelection(){
 $('ruleSelectAll').checked=editingRules.length>0&&ruleSelection.size===editingRules.length
 $('ruleSelectionCount').textContent=`已选 ${ruleSelection.size} 条`
 for(const action of ['enable','disable','delete'])$('ruleBatch-'+action).disabled=!ruleSelection.size
}
function selectRule(i,selected){
 if(selected)ruleSelection.add(i)
 else ruleSelection.delete(i)
 updateRuleSelection()
}
function selectAllRules(selected){
 ruleSelection=new Set(selected?editingRules.map((_,i)=>i):[])
 editingRules.forEach((_,i)=>{$('ruleSelect-'+i).checked=selected})
 updateRuleSelection()
}
function changeRuleGroup(indices,action){
 if(d.busy){toast('请等待当前操作完成');return false}
 if(!indices.size)return true
 const rows=[],selection=new Set()
 editingRules.forEach((r,i)=>{
  const affected=indices.has(i)
  if(affected&&action==='delete')return
  if(ruleSelection.has(i))selection.add(rows.length)
  rows.push(affected?{...r,Enabled:action==='enable'}:r)
 })
 changeRules(rows,selection)
 return true
}
function setRuleEnabled(i,enabled){
 if(!changeRuleGroup(new Set([i]),enabled?'enable':'disable'))render()
}
function deleteRule(i){changeRuleGroup(new Set([i]),'delete')}
function batchRules(action){changeRuleGroup(ruleSelection,action)}
function reorderRule(from,to){
 if(d.busy){toast('请等待当前操作完成');return false}
 if(from===to||from<0||to<0||from>=editingRules.length||to>=editingRules.length)return false
 const order=editingRules.map((_,i)=>i)
 order.splice(from,1);order.splice(to,0,from)
 const selection=new Set()
 const rows=order.map((i,index)=>{
  if(ruleSelection.has(i))selection.add(index)
  return editingRules[i]
 })
 changeRules(rows,selection)
 return true
}
function moveRule(i,delta,keepFocus=false){
 const to=i+delta
 if(!reorderRule(i,to)||!keepFocus)return
 const direction=to===0?'Down':to===editingRules.length-1?'Up':delta<0?'Up':'Down'
 $('rule'+direction+'-'+to).focus()
}
function startRuleDrag(event,index){
 if(d.busy){event.preventDefault();return}
 endRuleDrag()
 ruleDrag={index,row:null}
 event.dataTransfer.effectAllowed='move'
 event.dataTransfer.setData('text/plain',String(index+1))
}
function markRuleDrop(row,edge){
 ruleDrag.row?.classList.remove('rule-drop-before','rule-drop-after')
 ruleDrag.row=row
 if(row)row.classList.add('rule-drop-'+edge)
}
function overRule(event){
 if(!ruleDrag||d.busy)return
 event.preventDefault()
 event.dataTransfer.dropEffect='move'
 const row=event.currentTarget,bounds=row.getBoundingClientRect()
 markRuleDrop(row,event.clientY<bounds.top+bounds.height/2?'before':'after')
}
function leaveRule(event){
 const row=event.currentTarget
 if(ruleDrag?.row===row&&(!event.relatedTarget||!row.contains(event.relatedTarget)))markRuleDrop(null)
}
function dropRule(event,index){
 if(!ruleDrag)return
 event.preventDefault()
 const from=ruleDrag.index,bounds=event.currentTarget.getBoundingClientRect()
 const slot=index+(event.clientY<bounds.top+bounds.height/2?0:1)
 endRuleDrag()
 reorderRule(from,slot>from?slot-1:slot)
}
function endRuleDrag(){
 if(ruleDrag)markRuleDrop(null)
 ruleDrag=null
}
function ruleOptions(obj,value){
 return Object.entries(obj).map(([k,t])=>`<option value="${k}" ${value===k?'selected':''}>${t}</option>`).join('')
}
function openRuleTemplate(i){
 const [name,targets]=ruleTemplates[i]
 panel(`添加 ${name} 规则模板`,`<p class="note">以下常用域名将作为后缀规则追加到草稿末尾（包含根域名和子域名）。已有相同后缀和动作的规则会跳过。</p><ul class="rule-template-domains">${targets.split(' ').map(x=>`<li>${x}</li>`).join('')}</ul><label for="ruleTemplateAction">命中后</label><select id="ruleTemplateAction">${ruleOptions(ruleActions,'MAIN')}</select>${btn('添加到草稿',`addRuleTemplate(${i})`,'solid block')}`,'ruleTemplate')
}
function addRuleTemplate(i){
 if(d.busy)return toast('请等待当前操作完成')
 const action=$('ruleTemplateAction').value
 const existing=new Set(editingRules.filter(r=>r.Action===action).map(ruleTarget))
 const rows=ruleTemplates[i][1].split(' ').map(Value=>({Type:'DOMAIN-SUFFIX',Value,Action:action,Enabled:true})).filter(r=>!existing.has(ruleTarget(r)))
 hide()
 if(!rows.length)return toast('相同的模板规则已存在')
 changeRules([...editingRules,...rows])
}
function ruleExample(){
 const type=$('ruleType').value
 $('ruleValue').placeholder=ruleExamples[type]
 $('exampleTip').textContent=type==='DOMAIN-SUFFIX'?'包含根域名和所有子域名，不加 *.':type==='DOMAIN'?'仅匹配这个域名，不含子域名。':'单个 IP 可省略前缀长度。网段请填写网络起始地址。'
}
function editRule(i){
 if(ruleRequest?.task==='edit'||ruleRequest?.task==='save'){ruleId++;ruleRequest=null}
 const r=editingRules[i]||{Type:'DOMAIN-SUFFIX',Value:'',Action:'MAIN',Enabled:true}
 panel(i<0?'添加规则':'编辑规则',`<label for="ruleType">匹配方式</label><select id="ruleType" onchange="ruleExample()">${ruleOptions(ruleTypes,r.Type)}</select><label for="ruleValue">目标</label><input id="ruleValue" value="${esc(r.Value)}" autocomplete="off"><small id="exampleTip"></small><label for="ruleAction">命中后</label><select id="ruleAction">${ruleOptions(ruleActions,r.Action)}</select>${check('ruleEnabled','启用这条规则',ruleEnabled(r))}<p class="note">直连会绕过代理。拦截会拒绝连接。仅在保存整个列表后生效。</p><p id="editError" class="rulewarning" role="alert"></p>${btn('完成',`requestRules('edit',${i})`,'solid block')}`,'editRule')
 ruleExample();$('ruleValue').focus()
}
function requestRules(task,index=-1){
 if(d.busy)return toast('请等待当前操作完成')
 if(task==='save'&&!ruleDirty)return
 if(task==='check'){
  clearPreview()
  if(!ruleHost.trim()){
   ruleMatch={error:'请先输入域名或 IP'};updateRuleMatch();return
  }
 }
 const rows=editingRules.slice()
 if(task==='edit')rows[index<0?rows.length:index]={Type:$('ruleType').value,Value:$('ruleValue').value,Action:$('ruleAction').value,Enabled:$('ruleEnabled').checked}
 ruleRequest={task,generation:d.generation}
 send('rulePreview',{id:++ruleId,host:task==='check'?ruleHost:'',rules:rows})
}
function ruleReply(m){
 if(page!=='rules')return
 if(m.kind==='rulesSaved'){
  const replaceDraft=!ruleDirty||editingRules===ruleSaving
  d.rules=m.rows
  if(replaceDraft){
   editingRules=m.rows.map(x=>({...x}));ruleDirty=false
   resetRuleTools()
   if(activeDialog==='confirmRules')hide()
   render()
  }else{ruleSaving=null;rulesChanged()}
  return
 }
 if(m.id!==ruleId||!ruleRequest||ruleRequest.generation!==d.generation)return
 const {task}=ruleRequest
 ruleRequest=null
 if(task==='edit'){
  if(activeDialog!=='editRule')return
  if(m.error){$('editError').textContent=m.error;return}
  hide();changeRules(m.rows);return
 }
 if(task==='check'){
  ruleMatch=m.error?{error:m.error}:{current:typeof m.current==='string'?m.current:'当前匹配不可用',draft:m.result}
  updateRuleMatch()
 }
 if(m.error){
  if(task!=='check'){ruleListError=m.error;$('ruleAlerts').innerHTML=ruleAlertsView()}
  return
 }
 ruleListError='';ruleWarnings=m.warnings
 $('ruleAlerts').innerHTML=ruleAlertsView()
 if(task==='save'){
  const warnings=ruleNotices(m.rows,m.warnings)
  ruleRequest={task,generation:d.generation,rows:m.rows}
  if(warnings.length||!d.global&&d.sources.length){
   panel('保存自定义规则',`<p>${d.global?'切回规则模式后生效。':d.sources.length?'验证成功后切换到新配置，现有连接可能需要重连。验证失败会保留旧配置。':'添加订阅后生效。'}</p>${d.tun&&!d.global?'<p class="rulewarning">TUN 会短暂断开，期间可能直连。</p>':''}${warnings.map(x=>`<p class="rulewarning">${esc(x)}</p>`).join('')}${btn('确认保存',`saveRules(${m.id})`,'solid block')}${btn('继续编辑','hide()','outline block')}`,'confirmRules')
  }else saveRules(m.id)
 }
}
function saveRules(id){
 if(d.busy)return toast('请等待当前操作完成')
 if(id!==ruleId||!ruleRequest?.rows||ruleRequest.generation!==d.generation)return
 const {rows}=ruleRequest
 ruleRequest=null;ruleSaving=editingRules
 if(activeDialog==='confirmRules')hide()
 send('saveRules',{rules:rows})
}
