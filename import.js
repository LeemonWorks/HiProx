let intakeSeq=0,intake=null,exportId='',exportTimer
function resetIntake(){if(intake?.token)window.chrome.webview.postMessage({op:'forgetImport'});intakeSeq++;intake=null;exportId='';clearTimeout(exportTimer)}
function localActions(x){
 const local=!d.sources[x.sourceIndex]?.remote
 return '<div class="node-ops">'+btn('分享节点',`nodeRequest('nodeShare','${x.id}')`)+btn(local?'编辑节点':'复制到本地',`nodeRequest('nodeEdit','${x.id}')`)+(local?btn('删除节点',`deleteLocal('${x.id}')`,'outline danger-node'):'')+'</div>'
}
function nodeRequest(op,id){if(!d.busy){exportId=id;send(op,{id,request:++intakeSeq})}}
function deleteLocal(id){
 const x=node(id)
 if(lines.filter(y=>y.sourceIndex===x.sourceIndex).length===1){hide();send('remove',{index:x.sourceIndex});return}
 confirmPanel('删除本地节点','<p>确认删除「'+esc(x.name)+'」？线路将重新加载，可能会中断当前连接。</p>','确认删除',ok=>{if(ok)nodeRequest('nodeDelete',id)})
}
function addSource(text='',id=''){
 panel(id?'编辑本地节点':'添加订阅或节点',`<div class="intake">
 <div class="in-tabs">${btn('自动识别',"inTab(false)",'active','id="autoTab"')}${btn('手动填写',"inTab(true)",'','id="formTab"')}</div>
 <div id="dropBox"><label for="url">HTTPS 订阅地址、节点链接或配置文本</label>
 <textarea id="url" autocomplete="off" rows="5" spellcheck="false" placeholder="粘贴链接或配置，支持多行&#10;也可以拖入文件、粘贴二维码截图" oninput="detectText()"></textarea>
 <input hidden style="display:none" type="file" id="intakeFiles" multiple accept=".yml,.yaml,.json,.txt,.conf,.ini,.png,.jpg,.jpeg,.webp,.bmp" onchange="takeFiles(this.files);this.value=''">
 <div class="in-picks">${btn('选择文件或二维码',"$('intakeFiles').click()")}${id?'':btn('从 Clash Verge 导入',"previewIntake(true)")}</div>
 <div id="inHint" aria-live="polite"></div></div>
 <div id="inForm" hidden></div>
  ${id?'':'<label for="inRemark">来源备注 <small>可选</small></label><input maxlength="40" id="inRemark" placeholder="例如 · 日常线路">'}
  ${id?'':subscriptionFields()}
 <small class="privacy">本地解析 · 仅读取已确认的订阅地址，不使用在线转换服务。</small>
 <div id="inError" role="alert"></div><div id="inPreview"></div>
 <div class="dialog-actions">${btn('取消','hide()','outline','id="inCancel"')}${btn('预览节点','previewIntake()','solid','id="readNodes"')}</div></div>`,'intake')
 intake={id,files:[],form:false,request:intakeSeq}
 $('url').value=text;$('url').focus()
 if(text)detectText()
}
function inError(s){if($('inError'))$('inError').textContent=s;else toast(s,'warning')}
function classify(text){
 const s=text.trim()
 if(/^clash:\/\/(install-config|install-sub)\?/i.test(s)){
  try{const u=new URL(s).searchParams.get('url');if(u&&/^https:\/\//i.test(u))return {text:u,remote:true,name:''}}catch{}
 }
 if(/^https:\/\/[^\s]+$/i.test(s)){
  try{const u=new URL(s)
   if(!u.username&&!u.password&&(!/^https:\/\/[^/]+:\d+(?:\/?(?:#.*)?)?$/i.test(s)||u.search))return {text:s,remote:true,name:''}
  }catch{}
 }
 return {text:s,name:'',remote:false}
}
function textItems(raw){
 const rows=raw.trim().split(/\r?\n/).map(x=>x.trim()).filter(Boolean)
 if(rows.length>1&&rows.every(x=>/^[\w+.-]+:\/\//.test(x))){
  const links=rows.map(classify),local=links.filter(x=>!x.remote)
  return [...links.filter(x=>x.remote),...(local.length?[{name:'',text:local.map(x=>x.text).join('\n')}]:[])]
 }
 return [classify(raw)]
}
function detectText(){
 if(!intake)return
 intake.files=[];intakeSeq++
 const raw=$('url').value.trim(),items=textItems(raw)
 const count=items.filter(x=>x.remote).length
 let hint=count?count+' 个远程订阅':/^\s*(\{|\[)/.test(raw)?'JSON 配置':/^(proxies|outbounds):/m.test(raw)?'配置文件':raw.includes('://')?'节点链接 · '+raw.split(/\r?\n/).length+' 行':raw?'配置文本 / Base64':''
 if(!count&&raw.includes('://')){
  const kinds=[...new Set(raw.split(/\r?\n/).map(s=>/^([a-z0-9+.-]+):\/\//i.exec(s.trim())?.[1]?.toUpperCase()).filter(Boolean))]
  if(kinds.length)hint=kinds.slice(0,8).join(' · ')+'　'+raw.split(/\r?\n/).filter(x=>x.trim()).length+' 行'
 }
 $('inHint').textContent=hint
 $('readNodes').textContent=count?'读取订阅并预览':'预览节点'
}
const manualTypes={
 ss:['cipher','password'],ssr:['cipher','password','protocol','obfs','protocol-param','obfs-param'],
 vmess:['uuid','cipher','alterId','network','tls','servername'],vless:['uuid','flow','network','tls','servername','client-fingerprint'],
 trojan:['password','sni','network'],anytls:['password','sni'],hysteria:['auth-str','sni','up','down'],hysteria2:['password','sni','obfs','obfs-password'],
 tuic:['uuid','password','sni','congestion-controller','udp-relay-mode'],snell:['psk','version'],socks5:['username','password','tls'],http:['username','password','tls','sni'],
 wireguard:['ip','private-key','public-key','pre-shared-key','mtu']
}
const fieldLabels={name:'节点名称',server:'服务器',port:'端口',cipher:'加密方式',password:'密码',username:'用户名',network:'传输方式',tls:'启用 TLS',sni:'SNI',servername:'服务器名称 SNI',uuid:'UUID',flow:'流控 Flow',protocol:'协议参数',obfs:'混淆',version:'版本',psk:'预共享密钥',up:'上传带宽',down:'下载带宽','private-key':'私钥','public-key':'公钥'}
function manualForm(type,seed={}){
 const keys=['name','server','port',...manualTypes[type]],opts=Object.keys(manualTypes).map(t=>'<option '+(t===type?'selected':'')+' value="'+t+'">'+t.toUpperCase()+'</option>').join('')
 const extra=Object.fromEntries(Object.entries(seed).filter(([k])=>k!=='type'&&!keys.includes(k)))
 $('inForm').innerHTML='<div class="form-fields"><label>协议<select id="inType" onchange="switchProtocol(this.value)">'+opts+'</select></label>'+keys.map(k=>{
 const v=seed[k]??(k==='cipher'?(type==='vmess'?'auto':'aes-256-gcm'):k==='port'?443:k==='network'?'tcp':'')
 return '<label>'+esc(fieldLabels[k]||k)+(k==='tls'?'<select id="f-tls"><option value="">关闭</option><option value="yes" '+(v?'selected':'')+'>开启</option></select>':'<input autocomplete="off" spellcheck="false" id="f-'+k+'" type="'+(/password|private-key|psk|auth-str|pre-shared/.test(k)?'password':'text')+'" value="'+esc(v)+'">')+'</label>'
 }).join('')+'</div><details '+(Object.keys(extra).length?'open':'')+'><summary>高级参数 · JSON</summary><textarea rows="4" id="inExtra" spellcheck="false" placeholder=\'例如 {"udp":true}\'>'+esc(Object.keys(extra).length?JSON.stringify(extra,null,2):'')+'</textarea></details>'
}
function switchProtocol(type){manualForm(type,Object.fromEntries(['name','server','port'].map(k=>[k,$('f-'+k).value])))}
function formText(){
 const type=$('inType').value
 let row
 try{row=JSON.parse($('inExtra').value.trim()||'{}');if(!row||Array.isArray(row)||typeof row!=='object')throw Error()}catch{throw Error('高级参数需要填写 JSON 对象')}
 row.type=type
 for(const k of ['name','server','port',...manualTypes[type]]){
  const v=$('f-'+k).value
  if(v!=='')row[k]=k==='tls'?true:['port','alterId','version','mtu'].includes(k)?Number(v):v
 }
 if(!row.server||!Number.isInteger(row.port)||row.port<1||row.port>65535)throw Error('请输入服务器和有效端口')
 return JSON.stringify({proxies:[row]})
}
function inTab(form){
 if(!intake||form===intake.form)return
 inError('')
 if(form){
  let seed={}
  try{const obj=JSON.parse($('url').value);seed=obj?.proxies?.[0]||obj||{};if(!Object.hasOwn(manualTypes,seed.type))seed={}}catch{}
  manualForm(seed.type||'ss',seed);intake.touched=false;$('inForm').oninput=()=>{intake.touched=true}
 }else{
  if(intake.touched){try{$('url').value=formText();detectText()}catch{}}
 }
 intake.form=form;$('autoTab').classList.toggle('active',!form);$('formTab').classList.toggle('active',form)
 $('dropBox').hidden=form;$('inForm').hidden=!form;$('readNodes').textContent='预览节点'
}
async function readCode(file){
 const image=await createImageBitmap(file,{resizeQuality:'high'})
 try{
  const scale=Math.min(1,2400/Math.max(image.width,image.height)),c=document.createElement('canvas')
  c.width=Math.max(1,Math.round(image.width*scale));c.height=Math.max(1,Math.round(image.height*scale))
  const ctx=c.getContext('2d');ctx.fillStyle='#fff';ctx.fillRect(0,0,c.width,c.height);ctx.drawImage(image,0,0,c.width,c.height)
  const qr=jsQR(ctx.getImageData(0,0,c.width,c.height).data,c.width,c.height)
  if(!qr?.data)throw Error('未识别到二维码，请裁剪后重试')
  return qr.data
 }finally{image.close()}
}
async function takeFiles(files){
 if(!files?.length)return
 if(activeDialog!=='intake')addSource()
 const current=intake,items=[],warnings=[]
 const list=Array.from(files)
 if(list.length>32||list.reduce((s,f)=>s+f.size,0)>8000000)return inError('最多 32 个文件，合计不超过 8 MB')
 const seq=++intakeSeq
 $('inHint').textContent='正在本地识别…'
 for(const f of list){
  if(intake!==current||seq!==intakeSeq)return
  try{
   const image=f.type.startsWith('image/')||/\.(png|webp|bmp|jpe?g)$/i.test(f.name)
   const raw=image?await readCode(f):await f.text()
   items.push(...textItems(raw).map(x=>({...x,name:image?'':f.name})))
  }catch{warnings.push(f.name+' · 无法读取或未找到二维码')}
 }
 if(intake!==current||seq!==intakeSeq)return
 inError(warnings.join(' · '))
 if(!items.length){$('url').value='';current.files=[];$('inHint').textContent='未识别到可导入内容';return}
 $('url').value=items.map(x=>x.text).join('\n');current.files=items
 const count=items.filter(x=>x.remote).length
 $('inHint').textContent='已读取 '+items.length+' 项'+(count?' · '+count+' 个远程订阅':'')
 $('readNodes').textContent=count?'读取订阅并预览':'预览节点'
}
function previewIntake(verge=false){
 if(d.busy)return
 try{
  const items=verge?[]:intake.form?[{text:formText(),name:''}]:intake.files.length?intake.files:textItems($('url').value)
  if(!verge&&(!items.length||items.every(x=>!x.text)))return inError('请先粘贴链接、选择文件或填写节点')
  if(items.reduce((n,x)=>n+x.text.length,0)>8000000)return inError('输入过大，请分批导入')
  inError(verge?'正在读取本机缓存…':'正在识别并校验…')
   const download=items.some(x=>x.remote)?subscriptionOptions():undefined
   send(verge?'vergePreview':'previewImport',{request:++intakeSeq,id:intake.id,remark:$('inRemark')?.value||'',items,download})
 }catch(e){inError(e.message)}
}
function previewBack(){
  if(intake.token)window.chrome.webview.postMessage({op:'forgetImport'})
  intake.token=null
 $('inPreview').innerHTML=''
 for(const x of $('inPreview').parentElement.children)x.hidden=x.dataset.wasHidden==='true'
 inError('')
}
function previewShow(data){
 const {rows,errors,token}=data
 const box=$('inPreview')
 for(const x of box.parentElement.children){x.dataset.wasHidden=String(x.hidden);x.hidden=x!==box&&x.id!=='inError'}
 const dup=rows.filter(x=>x.duplicate).length
 intake.token=token
 intake.protectedDrop=!!data.protectedDrop
 box.innerHTML='<div class="in-count"><b>'+rows.length+' 个有效节点</b>'+nodeChip(dup+' 重复','node-protocol')+nodeChip(errors.length+' 异常','node-attention')+'</div>'+
   (data.replace?'<p class="import-overwrite" role="alert">将覆盖已有来源的节点配置。原有线路可能被移除，当前连接可能中断。</p>':'')+
  subscriptionReports(data.reports)+subscriptionDropNotice(data.protectedDrop)+
 (dup?'<small>重复节点默认保留，可在线路排除条件中筛选。</small>':'')+
 (errors.length?'<details open><summary>以下项目将跳过</summary><div class="in-issues">'+errors.map(esc).join('<br>')+'</div></details>':'')+
 '<div class="in-rows node-facts">'+rows.map(x=>'<div><b>'+esc(x.name)+'</b><small>'+esc(x.origin)+'</small><div class="node-chips">'+nodeChip(x.region,'node-region')+nodeChip(x.type.toUpperCase(),'node-protocol')+(x.duplicate?nodeChip('重复','node-attention'):'')+(x.filtered?nodeChip('已过滤'):'')+'</div></div>').join('')+'</div>'+
   '<div class="dialog-actions">'+btn('返回修改','previewBack()','outline','id="inPreviewBack"')+(token?btn(data.replace?'确认覆盖':intake.id?'保存修改':'确认导入 '+rows.length+' 个节点','commitIntake()','solid','id="inCommit" '+(data.protectedDrop?'disabled':'')):'')+'</div>'
  syncIntakeCommit()
  $('inPreviewBack').focus()
}
function subscriptionFields(options={}){
 const {Mode='auto',UserAgent='',Headers={},CrossOrigin=false,detectedAgent=''}=options
 const modes={auto:'自动（先直连，失败后尝试本地代理）',direct:'仅直连',proxy:'仅 HiProx 本地代理'}
 const headers=Object.entries(Headers||{}).map(([key,value])=>key+': '+value).join('\n')
 return `<details><summary>订阅下载设置</summary>
  <label for="inDownloadMode">下载方式</label><select id="inDownloadMode">${Object.entries(modes).map(([key,label])=>`<option value="${key}" ${Mode===key?'selected':''}>${label}</option>`).join('')}</select>
  <label for="inAgent">自定义 User-Agent <small>留空自动适配${detectedAgent?' · 上次成功：'+esc(detectedAgent):''}</small></label>
  <input id="inAgent" autocomplete="off" spellcheck="false" maxlength="512" value="${esc(UserAgent)}">
  <label for="inHeaders">自定义请求头 <small>每行一个，格式为 名称: 值</small></label>
  <textarea id="inHeaders" autocomplete="off" spellcheck="false" rows="3" maxlength="33808">${esc(headers)}</textarea>
  <label><input id="inCrossOrigin" type="checkbox" ${CrossOrigin?'checked':''}>允许跳转至其他 HTTPS 主机或端口</label>
  <small>跨源跳转不发送自定义 UA、请求头或引用来源；跳转地址可包含服务商指定的参数。</small></details>`
}
function subscriptionOptions(){
 const headers=Object.create(null),names=new Set()
 for(const line of $('inHeaders').value.split(/\r?\n/)){
  if(!line.trim())continue
  const colon=line.indexOf(':'),key=line.slice(0,colon).trim()
  if(colon<=0||!key||names.has(key.toLowerCase()))throw Error('请求头需要填写「名称: 值」，且名称不能重复')
  names.add(key.toLowerCase());headers[key]=line.slice(colon+1).trim()
 }
 return {Mode:$('inDownloadMode').value,UserAgent:$('inAgent').value.trim(),Headers:headers,CrossOrigin:$('inCrossOrigin').checked}
}
function subscriptionSettings(index){
 if(d.busy)return
 if(activeDialog==='intake')hide()
 send('subscriptionRequest',{index,request:++intakeSeq})
}
function showSubscriptionSettings(options){
 panel('订阅下载设置',`<p>${esc(options.name)}</p>${subscriptionFields(options)}
  ${options.integrity?'<p>上次应用的完整性统计</p>'+subscriptionReports([{name:options.name,stats:options.integrity}]):''}
  <div id="inError" role="alert"></div><div class="dialog-actions">${btn('取消','hide()')}${btn('保存',`saveSubscriptionSettings(${Number(options.index)})`,'solid')}</div>`,'intake')
 intake={subscription:true}
 $('inDownloadMode').closest('details').open=true
}
function saveSubscriptionSettings(index){
 try{send('saveSubscriptionRequest',{index,request:++intakeSeq,download:subscriptionOptions()})}
 catch(e){inError(e.message)}
}
function subscriptionReports(reports=[]){
 if(!reports.length)return ''
 return `<div class="in-rows node-facts">${reports.map(({index,name,nextName,stats,error,issues})=>`<div>
  <b>${esc(name)}${nextName&&nextName!==name?' → '+esc(nextName):''}</b>
  ${stats?`<small>有效 ${stats.Before} → ${stats.Accepted} · 跳过 ${stats.Rejected} · 重复 ${stats.Duplicates} · 提示 ${stats.Notices}</small>
   <small>去重线路 ${stats.PreviousUnique} → ${stats.CurrentUnique} · 新增 ${stats.Added} · 移除 ${stats.Removed}${stats.Protected?' · 已触发更新保护':''}</small>`:''}
  ${error?`<small role="alert">${esc(error)}</small>`:''}
  ${issues?.length?`<details><summary>查看跳过原因</summary>${issues.map(esc).join('<br>')}</details>`:''}
  ${Number.isInteger(index)?btn('下载设置',`subscriptionSettings(${index})`,'link'):''}</div>`).join('')}</div>`
}
function subscriptionDropNotice(protectedDrop){
 return protectedDrop?`<p role="alert">发现线路数减半、关键线路缺失或协议整体变更。异常更新不会自动覆盖缓存。</p>
  <label><input id="inAcceptDrop" type="checkbox" onchange="syncIntakeCommit()">确认使用突降后的订阅，接受移除旧线路</label>`:''
}
function showSubscriptionPreview(data){
 const {token,reports,protectedDrop,error,failed}=data
 panel('订阅更新预览',`${subscriptionReports(reports)||'<p>没有可更新的远程订阅。</p>'}
  ${failed?'<p>'+failed+' 份下载或校验失败，将保留缓存。</p>':''}
   ${token?subscriptionDropNotice(protectedDrop):''}<div id="inError" role="alert">${esc(error)}</div>`,'intake',
   btn(token?'保留缓存':'关闭','hide()','outline','id="cancelSubscriptionUpdate"')+
   (token?btn('确认更新','commitIntake()','solid','id="inCommit" '+(protectedDrop?'disabled':'')):''))
  intake={token,subscription:true,protectedDrop}
 syncIntakeCommit()
  $('cancelSubscriptionUpdate').focus()
}
function syncIntakeCommit(){
 const button=$('inCommit')
 if(!button)return
 button.disabled=!intake?.token||!!d?.busy||intake.commitRequest!=null||
  !!intake.protectedDrop&&$('inAcceptDrop')?.checked!==true
}
function commitIntake(){
 if(activeDialog!=='intake'||!intake?.token||d?.busy||intake.commitRequest!=null)return
 const acceptDrop=intake.protectedDrop&&$('inAcceptDrop')?.checked===true
 if(intake.protectedDrop&&!acceptDrop)return
 intake.commitRequest=++intakeSeq
 syncIntakeCommit()
 send('commitImport',{request:intake.commitRequest,token:intake.token,acceptDrop:!!acceptDrop})
}
function intakeResult(msg){
 if(msg.data.subscriptionPreview){showSubscriptionPreview(msg.data);return}
 if(msg.request!==intakeSeq)return
 const data=msg.data
 if(intake?.commitRequest===msg.request){
  intake.commitRequest=null
  syncIntakeCommit()
 }
 if(data.error)return inError(data.error)
 if(data.subscriptionRequest){showSubscriptionSettings(data.subscriptionRequest);return}
 if(data.done){if(activeDialog==='intake')hide();return}
 if(data.copied){toast('已复制节点配置');return}
 if(data.text){
  const x=node(exportId)
  if(!x)return
  if(data.qr===undefined){addSource(data.text,d.sources[x.sourceIndex].remote?'':x.id);if(Object.hasOwn(manualTypes,x.type))inTab(true);return}
  const id=x.id
  panel('分享节点',`<p>仅分享「${esc(x.name)}」的 Clash 配置，包含连接凭据。请仅交给可信的人。</p>${data.qr?'<img class="in-code" alt="节点二维码" src="data:image/png;base64,'+data.qr+'">':'<p>配置过长，请复制文本。</p>'}${btn('复制节点配置',`nodeRequest('nodeCopy','${id}')`,'solid block')}<small>二维码可用 HiProx 扫描，60 秒后自动关闭。</small>`,'exportNode')
  exportTimer=setTimeout(()=>{if(activeDialog==='exportNode')hide()},60000)
  return
 }
 if(!intake)return
 inError('');previewShow(data)
}
document.addEventListener('paste',e=>{
 if(!d||d.busy||!e.clipboardData)return
 const editor=e.target.closest('input,textarea,[contenteditable]')
 if(activeDialog==='intake'&&$('inPreview')&&!$('inPreview').innerHTML&&(!editor||editor.id==='url')&&!intake.form){
  if(e.clipboardData.files.length){e.preventDefault();takeFiles(e.clipboardData.files)}
  return
 }
 if(editor||activeDialog||!['home','lines','subs'].includes(page))return
 if(e.clipboardData.files.length){e.preventDefault();takeFiles(e.clipboardData.files);return}
 const raw=e.clipboardData.getData('text/plain').trim()
 if(raw){e.preventDefault();addSource(raw)}
})
document.addEventListener('dragover',e=>{e.preventDefault();if($('dropBox'))$('dropBox').classList.add('dragging')})
document.addEventListener('dragleave',()=>{$('dropBox')?.classList.remove('dragging')})
document.addEventListener('drop',e=>{
 e.preventDefault();$('dropBox')?.classList.remove('dragging')
 if(!d||d.busy||activeDialog&&activeDialog!=='intake')return
 if(intake?.subscription||intake?.form||$('inPreview')?.innerHTML)return
 if(e.dataTransfer.files.length)takeFiles(e.dataTransfer.files)
 else if(!activeDialog&&e.dataTransfer.getData('text/plain'))addSource(e.dataTransfer.getData('text/plain'))
})
