function aboutEntry(){
 const read=(title,file)=>btn(title,"send('notice',{key:'notice."+file+"'})",'outline')
 return `<section class="panel about-card">
 <div class="between"><div><h2>关于 HiProx <small>v${releaseVersion}</small></h2><small>© 2026 LeemonWorks · Windows x64</small></div>${chip('GPL-3.0-only')}</div>
 <div class="row">${read('更新日志','CHANGELOG.md')}${read('开源许可','LICENSE')}${read('第三方组件','THIRD_PARTY_NOTICES.md')}${read('隐私说明','PRIVACY.md')}${read('品牌说明','TRADEMARK.md')}</div>
 <div class="between"><div class="row">${btn('复制项目主页',"send('aboutLink',{key:'project'})",'link')}${btn('复制反馈地址',"send('aboutLink',{key:'issue'})",'link')}</div>
 ${btn('IP 数据由 DB-IP 提供 · 复制来源',"send('aboutLink',{key:'db'})",'link')}</div></section>`
}
function displayNotice(data){
 const title=key=>({'notice.LICENSE':'HiProx · GPL v3','notice.PRIVACY.md':'隐私说明','notice.TRADEMARK.md':'品牌说明','notice.CHANGELOG.md':'更新日志','notice.THIRD_PARTY_NOTICES.md':'第三方组件与致谢'})[key]||key.replace(/^notice\./,'')
 const list=data.names.map(key=>`<option value="${esc(key)}" ${key===data.key?'selected':''}>${esc(title(key))}</option>`).join('')
 panel('关于 HiProx',`<select class="notice-picker" aria-label="选择文档" onchange="send('notice',{key:this.value})">${list}</select><pre tabindex="0" class="notice-body">${esc(data.text)}</pre>`,'notice')
}
