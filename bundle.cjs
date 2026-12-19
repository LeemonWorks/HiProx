const fs=require("node:fs"),read=p=>fs.readFileSync(p,'utf8')
function bundle(){
 const release=read('HiProx.csproj').match(/<Version>(\d+\.\d+\.\d+)<\/Version>/)[1]
 let html=read('base.html').split('</style>')[0].replace(' · 交互原型','').replace('<title>',`<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; img-src data:; base-uri 'none'; form-action 'none'"><title>`)
 // SVG Logos by Gil Barbara (@iconify-json/logos 1.2.21, CC0), https://github.com/gilbarbara/logos
 // Simple Icons (@iconify-json/simple-icons 1.2.107 for additions): Wikipedia, Amazon, BBC, Netflix, NYT.
 // Disney+ and Copilot use simplified local artwork. Trademarks belong to their owners.
 const icons={}
 for(const [name,svg] of Object.entries(require('./vendor/sites.json'))){
  if(!svg.startsWith('<svg')||/<script|<image|<foreignObject|href=|\son\w+=|url\((?!#)/i.test(svg))throw Error(name)
  icons[name]='data:image/svg+xml;base64,'+Buffer.from(svg).toString('base64')
 }
 for(const [,label] of read('engine/SiteCatalog.cs').matchAll(/\["[^"]+"\]\s*=\s*\(?"([^"]+)"/g)){
  if(!Object.hasOwn(icons,label))throw Error('Missing site icon: '+label)
 }
 const logo=`const releaseVersion=${JSON.stringify(release)},appVersion=releaseVersion,siteIcons=${JSON.stringify(icons)};\n`+read('scene.js')
html+=read('skin.css')+read('layout.css')+read('source.css')+read('health.css')+read('modes.css')+read('share.css')+read('rules.css')+read('tags.css')+read('sites.css')+read('upgrade.css')+read('modern.css')+read('monitor.css')+read('vault.css')+read('desktop.css')+read('interior.css')+read('soft.css')+read('finish.css')+read('import.css')+read('about.css')+read('speed.css')+read('network.css')+read('design51.css')+read('inner51.css')+read('surface.css')+'</style>'+ `<body><div class="wrap" id="hdr"></div><div id="busy" hidden>正在处理，请稍候…</div><div class="wrap"><main id="app"></main><div class="between statusbar" id="foot"></div></div><div id="modal"></div><div role="status" id="toast"></div><script>`+logo+'\n'+read('udp-risk.js')+'\n'+read('health.js')+'\n'+read('sites.js')+'\n'+read('rules.js')+'\n'+read('manage.js')+'\n'+read('about.js')+'\n;\n'+['locale.js','monitor.js','vault.js','strategy.js','desktop.js','art.js','clay.js','vendor/jsQR.js','import.js','network.js','help51.js','live.js','surface.js'].map(read).join('\n;\n')+'\n</script></body></html>'
 return html
}
module.exports=bundle
if(require.main===module)fs.writeFileSync('app.html',bundle())
