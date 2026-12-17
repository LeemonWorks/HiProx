const assert=require('node:assert/strict')
const {readFileSync}=require('node:fs')
const {join}=require('node:path')
const {test}=require('node:test')
const vm=require('node:vm')

const source=readFileSync(join(__dirname,'rules.js'),'utf8')
const harness=`
 let d={rules:[],sources:[{}],generation:1,busy:false,global:false,tun:false}
 let page='rules',activeDialog='',dialog='',html='',focused='',toastMessage=''
 const elements=new Map(),sent=[]
 function $(id){
  if(!elements.has(id))elements.set(id,{textContent:'',focus(){focused=id}})
  return elements.get(id)
 }
 const esc=x=>String(x??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]))
 const btn=(label,fn,cls='outline',attr='')=>'<button class="'+cls+'" onclick="'+fn+'" '+attr+'>'+label+'</button>'
 const check=(id,label,value)=>'<label><input id="'+id+'" '+(value?'checked':'')+'>'+label+'</label>'
 const panel=(title,content,type)=>{activeDialog=type;dialog=title+content}
 let confirmAnswer
 const confirmPanel=(title,content,label,answer)=>{panel(title,content,'confirmation');confirmAnswer=answer}
 const hide=()=>{activeDialog='';dialog=''}
 const send=(op,args)=>sent.push({op,...args})
 const render=()=>{html=rulesView()}
 const toast=msg=>{toastMessage=msg}
 const row=(Value,Action='MAIN',Enabled=true,Type='DOMAIN-SUFFIX')=>({Type,Value,Action,Enabled})
 const values=()=>editingRules.map(r=>r.Value)
 const saves=()=>sent.filter(m=>m.op==='saveRules')
 const last=()=>sent.at(-1)
 function enter(rows=[]){
  d.rules=rows
  editingRules=rows.map(r=>({...r}))
  ruleDirty=false;ruleHost='';ruleProcess=''
  resetRuleTools();render()
 }
 function preview(fields={}){
  const {id,rules}=last()
  ruleReply({kind:'rulePreview',id,rows:rules,warnings:[],...fields})
 }
`
function scenario(name,body){
 test(name,()=>vm.runInNewContext(harness+'\n'+source+'\n'+body,{assert},{filename:'rules-test.cjs'}))
}

scenario('五种模板可选择动作，只追加新规则并可撤销',`
 enter([row('CLAUDE.AI.','DIRECT',false)])
 for(const name of ['Claude','ChatGPT','Gemini','Google','GitHub'])assert.ok(html.includes(name))
 const firstDomains=['claude.ai','chatgpt.com','gemini.google.com','google.com','github.com']
 for(let i=0;i<firstDomains.length;i++){
  openRuleTemplate(i)
  assert.ok(dialog.includes(firstDomains[i]))
  $('ruleTemplateAction').value='DIRECT'
  addRuleTemplate(i)
  assert.ok(editingRules.some(r=>r.Value===(i===0?'anthropic.com':firstDomains[i])&&r.Action==='DIRECT'))
  assert.equal(last().op,'rulePreview')
  assert.equal(last().host,'')
 }
 assert.deepEqual(d.rules,[row('CLAUDE.AI.','DIRECT',false)])
 assert.match(html,/未应用/)
 const count=editingRules.length
 openRuleTemplate(0);addRuleTemplate(0)
 assert.equal(editingRules.length,count)
 assert.match(toastMessage,/已存在/)
 for(let i=0;i<firstDomains.length;i++)undoRuleChange()
 assert.deepEqual(editingRules,d.rules)
 assert.equal(ruleDirty,false)
 assert.equal(saves().length,0)
`)

scenario('选择随排序移动，批量启停删除和单条操作可按步撤销',`
 enter([row('a.example'),row('b.example'),row('c.example','REJECT',false)])
 selectRule(0,true);selectRule(2,true)
 assert.match($('ruleSelectionCount').textContent,/2 条/)
 moveRule(0,1,true)
 assert.deepEqual(values(),['b.example','a.example','c.example'])
 assert.deepEqual([...ruleSelection],[1,2])
 assert.equal(focused,'ruleDown-1')
 batchRules('disable')
 assert.deepEqual(editingRules.map(ruleEnabled),[true,false,false])
 batchRules('enable')
 assert.deepEqual(editingRules.map(ruleEnabled),[true,true,true])
 batchRules('delete')
 assert.deepEqual(values(),['b.example'])
 assert.equal(ruleSelection.size,0)
 undoRuleChange()
 assert.deepEqual(values(),['b.example','a.example','c.example'])
 assert.deepEqual([...ruleSelection],[1,2])
 undoRuleChange();undoRuleChange();undoRuleChange()
 assert.deepEqual(editingRules,d.rules)
 assert.deepEqual([...ruleSelection],[0,2])
 setRuleEnabled(0,false);deleteRule(1)
 assert.deepEqual([...ruleSelection],[0,1])
 assert.equal(editingRules[0].Enabled,false)
 selectAllRules(true)
 assert.equal($('ruleSelectAll').checked,true)
 assert.equal($('ruleSelect-1').checked,true)
 selectAllRules(false)
 assert.equal($('ruleBatch-delete').disabled,true)
 restoreRules()
 assert.equal(ruleDirty,false)
 undoRuleChange()
 assert.equal(ruleDirty,true)
 assert.equal(saves().length,0)
`)

scenario('拖动支持放在目标上方或下方，并清除取消时的标记',`
 enter([row('a.example'),row('b.example'),row('c.example')])
 selectRule(0,true)
 const markers=new Set()
 const currentTarget={
  classList:{add:x=>markers.add(x),remove:(...xs)=>xs.forEach(x=>markers.delete(x))},
  getBoundingClientRect:()=>({top:10,height:20}),contains:()=>false
 }
 const dataTransfer={setData(type,value){this.value=value}}
 let prevented=0
 const event={currentTarget,dataTransfer,clientY:25,preventDefault(){prevented++}}
 overRule(event)
 assert.equal(prevented,0)
 startRuleDrag(event,0);overRule(event)
 assert.equal(dataTransfer.dropEffect,'move')
 assert.ok(markers.has('rule-drop-after'))
 dropRule(event,2)
 assert.deepEqual(values(),['b.example','c.example','a.example'])
 assert.deepEqual([...ruleSelection],[2])
 assert.equal(markers.size,0)
 event.clientY=12
 startRuleDrag(event,2);overRule(event)
 assert.ok(markers.has('rule-drop-before'))
 leaveRule(event)
 assert.equal(markers.size,0)
 dropRule(event,0)
 assert.deepEqual(values(),['a.example','b.example','c.example'])
 startRuleDrag(event,0);overRule(event);endRuleDrag()
 assert.equal(markers.size,0)
 assert.equal(ruleDrag,null)
`)

scenario('并排显示已保存和草稿结果，保留覆盖提示并识别重复和冲突',`
 enter([row('example.com'),row('EXAMPLE.com.'),row('example.com','REJECT')])
 d.global=true;render()
 assert.match(html,/已保存/)
 assert.match(html,/全局暂停/)
 assert.match(html,/预览切回规则模式/)
 assert.match(html,/重复/)
 assert.match(html,/冲突/)
 requestRules('check')
 assert.match($('ruleCheckStatus').textContent,/请先输入/)
 ruleHost='a.example.com';requestRules('check')
 assert.equal(last().host,'a.example.com')
 preview({current:'命中第 1 条 · 主线路',result:'命中第 3 条 · 拦截',warnings:['第 3 条已被覆盖 <信息>']})
 assert.equal($('ruleCurrent').textContent,'命中第 1 条 · 主线路')
 assert.equal($('ruleDraft').textContent,'命中第 3 条 · 拦截')
 assert.match($('ruleAlerts').innerHTML,/覆盖 &lt;信息&gt;/)
 assert.match(rulesView(),/命中第 3 条 · 拦截/)
 ruleHost='b.example.com';requestRules('check')
 const stale=last().id
 ruleHost='c.example.com';clearPreview()
 ruleReply({kind:'rulePreview',id:stale,current:'过期',result:'过期',warnings:[]})
 assert.equal($('ruleCurrent').textContent,'—')
 assert.equal($('ruleDraft').textContent,'—')
 requestRules('check');preview({result:'报告草稿'})
 assert.equal($('ruleCurrent').textContent,'当前匹配不可用')
 requestRules('check');preview({error:'无效输入'})
 assert.equal($('ruleCheckStatus').textContent,'无效输入')
 assert.equal($('ruleDraft').textContent,'—')
`)

scenario('编辑先验证，确认后才发送保存，收到回执才标为已保存',`
 enter()
 editRule(-1)
 $('ruleType').value='DOMAIN'
 $('ruleValue').value='INVALID VALUE'
 $('ruleAction').value='MAIN'
 $('ruleEnabled').checked=true
 requestRules('edit',-1);preview({error:'第 1 条 · 无效'})
 assert.equal(activeDialog,'editRule')
 assert.match($('editError').textContent,/无效/)
 assert.equal(editingRules.length,0)
 $('ruleValue').value='Example.com'
 requestRules('edit',-1);preview({rows:[row('example.com','MAIN',true,'DOMAIN')]})
 assert.equal(activeDialog,'')
 assert.deepEqual(values(),['example.com'])
 assert.equal(saves().length,0)
 requestRules('save');preview({error:'保存前验证失败'})
 assert.match($('ruleAlerts').innerHTML,/验证失败/)
 assert.equal(saves().length,0)
 requestRules('save');preview()
 assert.equal(activeDialog,'confirmRules')
 assert.equal(saves().length,0)
 const cancelled=ruleId
 hide();setRuleEnabled(0,false);saveRules(cancelled)
 assert.equal(saves().length,0)
 selectAllRules(true)
 d.tun=true
 requestRules('save');preview({warnings:['后端警告 <覆盖>']})
 assert.match(dialog,/TUN/)
 assert.match(dialog,/后端警告 &lt;覆盖&gt;/)
 saveRules(ruleId)
 assert.equal(saves().length,1)
 assert.equal(activeDialog,'')
 assert.equal(ruleDirty,true)
 assert.equal(last().rules[0].Enabled,false)
 ruleReply({kind:'rulesSaved',rows:last().rules})
 assert.equal(ruleDirty,false)
 assert.match(html,/已保存/)
 assert.equal(ruleSelection.size,0)
 assert.equal(ruleUndo.length,0)
`)

scenario('全局模式或无订阅时保留原确认分支和页面重置行为',`
 enter([row('example.com')])
 d.global=true
 selectAllRules(true);setRuleEnabled(0,false)
 ruleHost='a.example.com';requestRules('check')
 const stale=last().id
 enter(d.rules)
 ruleReply({kind:'rulePreview',id:stale,current:'过期',result:'过期',warnings:[]})
 assert.equal(ruleSelection.size,0)
 assert.equal(ruleUndo.length,0)
 assert.equal(ruleMatch,null)
 setRuleEnabled(0,false);requestRules('save');preview()
 assert.equal(saves().length,1)
 assert.equal(activeDialog,'')
 ruleReply({kind:'rulesSaved',rows:last().rules})
 assert.match(html,/全局暂停/)
 d.global=false;d.sources=[]
 setRuleEnabled(0,true);requestRules('save');preview({warnings:['覆盖']})
 assert.equal(saves().length,1)
 assert.match(dialog,/添加订阅后生效/)
`)

scenario('进程和域名关键词参与预览，显示同一连接的规则冲突',`
 enter([row('Test App.EXE','DIRECT',true,'PROCESS-NAME'),
  row('test app.exe','REJECT',true,'PROCESS-NAME'),
  row('EXAMPLE','REJECT',true,'DOMAIN-KEYWORD'),
  row('example','MAIN',true,'DOMAIN-KEYWORD')])
 assert.match(html,/域名关键词/)
 assert.match(html,/应用进程/)
 assert.match(html,/第 2 条与第 1 条/)
 assert.match(html,/第 4 条与第 3 条/)
 editRule(0);$('ruleType').value='PROCESS-NAME';ruleExample()
 assert.match($('exampleTip').textContent,/不带路径/)
 $('ruleType').value='DOMAIN-KEYWORD';ruleExample()
 assert.match($('exampleTip').textContent,/字面关键词/)
 hide()
 ruleProcess='Test App.EXE';requestRules('check')
 assert.equal(last().host,'')
 assert.equal(last().process,'Test App.EXE')
 ruleHost='www.example.org';requestRules('check')
 assert.equal(last().host,'www.example.org')
 preview({current:'第 1 条',result:'第 1 条',conflict:'远程 <冲突>',currentConflict:'当前冲突'})
 assert.equal($('ruleConflict').textContent,'远程 <冲突>')
 assert.equal($('ruleCurrentConflict').textContent,'当前冲突')
 assert.match(rulesView(),/远程 &lt;冲突&gt;/)
 moveRule(2,-1)
 assert.equal(last().host,'www.example.org')
 assert.equal(last().process,'Test App.EXE')
`)

scenario('远程规则集独立管理，变更触发重新检查并保留草稿',`
 enter([row('example.org')]);setRuleEnabled(0,false)
 addRemoteRules()
 $('remoteRuleName').value=' 例子 '
 $('remoteRuleUrl').value='http://example.test/rules'
 $('remoteRuleAction').value='DIRECT'
 changeRemoteRules('add')
 assert.match(toastMessage,/HTTPS/)
 assert.equal(activeDialog,'remoteRulesAdd')
 $('remoteRuleUrl').value='https://example.test/rules'
 changeRemoteRules('add')
 assert.deepEqual(last(),{op:'remoteRules',command:'add',name:'例子',url:'https://example.test/rules',action:'DIRECT'})
 assert.equal(activeDialog,'')
 ruleProcess='test.exe';requestRules('check')
 const stale=last().id
 const old=d
 const set={id:'fixture-id',name:'<远程>',enabled:true,count:3,action:'DIRECT',updated:'2026-12-01T00:00:00Z'}
 d={...old,remoteRuleSets:[set],generation:2,busy:true}
 syncRuleContext(old)
 assert.match(html,/&lt;远程&gt;/)
 assert.doesNotMatch(html,/<远程>/)
 ruleReply({kind:'rulePreview',id:stale,result:'过期',warnings:[]})
 assert.equal(ruleMatch,null)
 const busy=d;d={...d,busy:false};syncRuleContext(busy)
 assert.equal(last().process,'test.exe')
 preview({result:'命中远程规则'})
 assert.equal($('ruleDraft').textContent,'命中远程规则')
 changeRemoteRules('update',0)
 assert.deepEqual(last(),{op:'remoteRules',command:'update',id:'fixture-id'})
 changeRemoteRules('enable',0)
 assert.deepEqual(last(),{op:'remoteRules',command:'enable',id:'fixture-id',enabled:false})
 removeRemoteRules(0)
 assert.match(dialog,/&lt;远程&gt;/)
 confirmAnswer(false)
 assert.equal(last().command,'enable')
 removeRemoteRules(0)
 confirmAnswer(true)
 assert.deepEqual(last(),{op:'remoteRules',command:'remove',id:'fixture-id'})
 assert.equal(ruleDirty,true)
 assert.equal(editingRules[0].Enabled,false)
 assert.equal(saves().length,0)
`)
