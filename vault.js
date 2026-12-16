let vaultPending=null
let vaultFrame=0

function vaultPage(){
 const state=d?.vault
 return `<div id="vault">
  <div class="vault-heading"><div><h1>配置保险库</h1><p>备份订阅及缓存、规则、收藏和应用偏好。快照仅限当前 Windows 账户；密码备份可跨设备使用。</p></div>
  <button type="button" class="outline" data-vault-action onclick="vaultSend('vaultSnapshot')">创建手动快照</button></div>
  <div class="vault-status" id="vaultStatus" role="status" aria-live="polite"></div>
  <button type="button" id="vaultCancel" class="outline" onclick="vaultCancelOperation()" hidden>取消进行中的操作</button>
  <div id="vaultPreview">${vaultPreviewHtml(state?.preview)}</div>
  <div class="vault-grid">
   <section class="panel vault-section"><h2>密码加密备份</h2>
    <p>使用独立、足够强的备份密码。丢失密码后，无法解密便携备份。</p>
    <div class="vault-actions">
     <button type="button" class="solid" data-vault-action onclick="vaultOpen('vaultExport')">导出加密备份</button>
     <button type="button" class="outline" data-vault-action onclick="vaultOpen('vaultImport')">选择备份并预览</button>
    </div>
   </section>
   <section class="panel vault-section"><h2>手动 WebDAV 同步</h2>
    <div id="vaultDav">${vaultDavHtml(state)}</div>
   </section>
  </div>
  <div id="vaultEditor" hidden></div>
  <section class="panel vault-section"><h2>本机快照</h2>
   <p>自动快照在配置应用前创建。确认恢复时会另存恢复前快照，即使自动快照已关闭。</p>
   <div id="vaultSnapshots">${vaultSnapshotsHtml(state)}</div>
  </section>
  <section class="panel vault-section"><h2>保险库设置</h2>
   <form id="vaultOptions" class="vault-options" autocomplete="off" onsubmit="event.preventDefault();vaultSaveOptions()">
    <label><input id="vaultAutomatic" type="checkbox" ${state?.automatic?'checked':''}> 配置变更前创建自动快照</label>
    <label for="vaultKeep">最多保留快照数 <input id="vaultKeep" type="number" min="1" max="50" step="1" value="${state?.keep??10}" required></label>
    <label><input id="vaultWebDav" type="checkbox" ${state?.webDav?'checked':''}> 启用手动 WebDAV 同步</label>
    <button type="submit" class="outline" data-vault-action>保存保险库设置</button>
   </form>
   <p>手动和自动快照共用保留额度。保存较低额度会立即清理最旧的快照。</p>
  </section>
 </div>`
}

function vaultDavHtml(state){
 return state?.webDav?`<p>仅在点击上传或下载时连接指定 HTTPS 地址。WebDAV 登录信息仅用于本次请求。</p>
  <div class="vault-actions">
   <button type="button" class="outline" data-vault-action onclick="vaultOpen('vaultUpload')">加密并上传</button>
   <button type="button" class="outline" data-vault-action onclick="vaultOpen('vaultDownload')">下载并预览</button>
  </div>`:'<p>尚未启用。启用后仍需逐次确认上传或下载。</p>'
}

function vaultSnapshotsHtml(state){
 const snapshots=state?.snapshots||[]
 if(!snapshots.length)return '<p>暂无快照。</p>'
 const kinds={apply:'应用前自动快照',sources:'来源变更前',rules:'规则变更前',routing:'选路变更前',
  settings:'设置变更前',manual:'手动快照',restore:'恢复前快照'}
 return `<ul class="vault-snapshots">${snapshots.map(x=>`<li><div>
  <strong>${esc(kinds[x.kind]||'配置快照')}</strong>
  <time datetime="${esc(x.time)}">${esc(new Date(x.time).toLocaleString())}</time>
 </div><button type="button" class="outline" data-vault-action data-snapshot="${esc(x.id)}"
 onclick="vaultSend('vaultPreviewSnapshot',{snapshot:this.dataset.snapshot})">预览回滚</button></li>`).join('')}</ul>`
}

function vaultPreviewHtml(preview){
 if(!preview)return ''
 return `<section class="panel vault-section vault-preview" aria-labelledby="vaultPreviewTitle">
  <h2 id="vaultPreviewTitle">配置差异预览</h2>
  <p>来源：${esc(preview.source)}。来源和线路变更使用摘要显示。</p>
  ${preview.changes.length?`<div class="vault-diff"><table><thead><tr><th scope="col">项目</th><th scope="col">当前</th><th scope="col">待恢复</th></tr></thead>
   <tbody>${preview.changes.map(x=>`<tr><th scope="row">${esc(x.item)}</th><td>${esc(x.before)}</td><td>${esc(x.after)}</td></tr>`).join('')}</tbody></table></div>`:
   '<p>未发现配置差异。</p>'}
  <p>${preview.empty?'此备份没有来源。恢复将停止当前内核及其代理。':'确认后将验证候选线路；切换时现有连接可能中断。'}</p>
  <div class="vault-actions">
   <button type="button" class="solid" data-vault-action data-token="${esc(preview.token)}" onclick="vaultSend('vaultRestore',{token:this.dataset.token})">${preview.source==='本机快照'?'确认回滚':'确认恢复'}</button>
   <button type="button" class="outline" data-vault-action onclick="vaultSend('vaultDiscard')">放弃预览</button>
  </div>
 </section>`
}

function vaultOpen(op){
 if(d.busy||vaultPending)return
 const remote=op==='vaultUpload'||op==='vaultDownload'
 const creating=op==='vaultExport'||op==='vaultUpload'
 const titles={vaultExport:'导出密码加密备份',vaultImport:'选择要恢复的备份',vaultUpload:'上传加密备份',vaultDownload:'下载加密备份'}
 const editor=$('vaultEditor')
 editor.hidden=false
 editor.innerHTML=`<section class="panel vault-section" aria-labelledby="vaultEditorTitle">
  <h2 id="vaultEditorTitle">${titles[op]}</h2>
  <form class="vault-fields" autocomplete="off" onsubmit="event.preventDefault();vaultSubmit('${op}')">
   ${remote?`<label for="vaultAddress">HTTPS 文件地址</label>
    <input id="vaultAddress" type="password" inputmode="url" autocomplete="off" maxlength="2048" required>
    <small>使用完整文件地址，例如 https://dav.example.com/backup/HiProx.proxyhelm。</small>
    <label for="vaultUser">WebDAV 用户名（可选）</label>
    <input id="vaultUser" type="password" autocomplete="off" maxlength="256">
    <label for="vaultWebPassword">WebDAV 密码（可选）</label>
    <input id="vaultWebPassword" type="password" autocomplete="off" maxlength="1024">`:''}
   ${op==='vaultImport'?`<label class="vault-check"><input id="vaultLegacy" type="checkbox" onchange="vaultLegacyChanged()"> 旧版备份（仅限原 Windows 账户）</label>`:''}
   <label for="vaultPassword">备份加密密码${creating?'（至少 12 个字符）':''}</label>
   <input id="vaultPassword" type="password" autocomplete="off" maxlength="256" ${creating?'minlength="12"':''} required>
   ${creating?`<label for="vaultConfirm">再次输入备份密码</label>
    <input id="vaultConfirm" type="password" autocomplete="off" minlength="12" maxlength="256" required>`:''}
   ${op==='vaultUpload'?`<label class="vault-check"><input id="vaultOverwrite" type="checkbox" required> 同意写入此地址，并替换已有的远端备份。</label>`:''}
   <div class="vault-actions">
    <button type="submit" class="solid" data-vault-action>${remote?(creating?'确认上传':'下载并校验'):(creating?'选择保存位置':'选择备份文件')}</button>
    <button type="button" class="outline" onclick="vaultCloseEditor()">取消</button>
   </div>
  </form>
 </section>`
 editor.querySelector('input[type=password]').focus()
}

function vaultClearFields(){
 $('vaultEditor')?.querySelectorAll('input[type=password]').forEach(input=>{input.value=''})
}

function vaultCloseEditor(){
 const editor=$('vaultEditor')
 if(!editor)return
 vaultClearFields()
 editor.replaceChildren()
 editor.hidden=true
}

function vaultLegacyChanged(){
 const password=$('vaultPassword')
 password.value=''
 password.disabled=$('vaultLegacy').checked
 password.required=!password.disabled
}

function vaultSubmit(op){
 if(d.busy||vaultPending)return
 const args={password:$('vaultPassword').value}
 if($('vaultConfirm')){
  args.confirmation=$('vaultConfirm').value
  if(args.password!==args.confirmation){toast('两次输入的备份密码不一致');return}
 }
 if($('vaultLegacy'))args.legacy=$('vaultLegacy').checked
 if($('vaultAddress')){
  args.address=$('vaultAddress').value
  args.user=$('vaultUser').value
  args.webPassword=$('vaultWebPassword').value
 }
 vaultCloseEditor()
 vaultSend(op,args)
}

function vaultSaveOptions(){
  if(d.busy||vaultPending)return
  const keep=$('vaultKeep').valueAsNumber
  const options={keep,automatic:$('vaultAutomatic').checked,webDav:$('vaultWebDav').checked}
  if((d.vault?.snapshots?.length||0)>keep){
   confirmPanel('降低快照保留额度','<p>降低保留额度会立即删除最旧的快照，继续保存？</p>','继续保存',ok=>{if(ok)vaultSend('vaultOptions',options)})
   return
  }
  vaultSend('vaultOptions',options)
}

function vaultSend(op,args={}){
 if(!d?.vault||d.busy||vaultPending)return
 const bytes=crypto.getRandomValues(new Uint8Array(16))
 const request=Array.from(bytes,x=>x.toString(16).padStart(2,'0')).join('')
 vaultPending={request,started:Date.now(),cancelling:false}
 send(op,{...args,request})
 vaultRefresh()
}

function vaultCancelOperation(){
 const state=d?.vault
 if(!vaultPending||!state?.canCancel||state.running!==vaultPending.request)return
 vaultPending.cancelling=true
 window.chrome.webview.postMessage({op:'vaultCancel',request:state.running,generation:d.generation})
 vaultRefresh()
}

function vaultRefresh(){
 const state=d?.vault
 if(!state)return
 if(vaultPending&&(state.result?.request===vaultPending.request||
    (!d.busy&&!state.running&&Date.now()-vaultPending.started>3500)))vaultPending=null
 const root=$('vault')
 if(!root)return
 const update=(id,key,html)=>{
  const el=$(id)
  if(el.vaultKey===key)return
  el.vaultKey=key
  el.innerHTML=html()
 }
 update('vaultPreview',state.preview?.token,()=>vaultPreviewHtml(state.preview))
 update('vaultSnapshots',JSON.stringify(state.snapshots),()=>vaultSnapshotsHtml(state))
 update('vaultDav',state.webDav,()=>vaultDavHtml(state))
 const options=$('vaultOptions')
 const settingsKey=`${state.keep}/${state.automatic}/${state.webDav}`
 if(options.vaultKey!==settingsKey){
  options.vaultKey=settingsKey
  $('vaultKeep').value=state.keep
  $('vaultAutomatic').checked=state.automatic
  $('vaultWebDav').checked=state.webDav
 }
 const status=$('vaultStatus')
 const message=vaultPending?(vaultPending.cancelling?'正在取消，等待当前步骤结束…':'正在处理保险库操作…'):
  [state.result?.message,state.warning].filter(Boolean).join(' · ')
 if(status.textContent!==message)status.textContent=message
 status.dataset.status=vaultPending?'pending':state.result?.status||''
 const cancel=$('vaultCancel')
 cancel.hidden=!state.canCancel||state.running!==vaultPending?.request
 cancel.disabled=!!vaultPending?.cancelling
 root.querySelectorAll('[data-vault-action]').forEach(button=>{button.disabled=!!(d.busy||vaultPending)})
}

window.chrome?.webview?.addEventListener('message',event=>{
 if(event.data?.kind==='conceal')vaultClearFields()
 if(!event.data?.vault||vaultFrame)return
 vaultFrame=requestAnimationFrame(()=>{vaultFrame=0;vaultRefresh()})
})
