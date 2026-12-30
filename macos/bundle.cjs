const fs = require('node:fs')
const bundle = require('../bundle.cjs')

function macView(machine) {
  const plist = fs.readFileSync(require('node:path').join(__dirname, 'App/Info.plist'), 'utf8')
  const build = plist.match(/<key>CFBundleVersion<\/key>\s*<string>(\d+)<\/string>/)?.[1]
  const version = plist.match(/<key>CFBundleShortVersionString<\/key>\s*<string>(\d+\.\d+\.\d+)<\/string>/)?.[1]
  const desktopUpdates = fs.readFileSync(require('node:path').join(__dirname, 'Session/DesktopUpdates.cs'), 'utf8')
  if (!version || !desktopUpdates.includes('MacVersion = "' + version + '";')) throw new Error('Mac version mismatch')
  const phrases = [
    ['通用与外观','General & appearance','一般與外觀'],
    ['代理与端口','Proxy & ports','代理與連接埠'],
    ['智能 DNS','Smart DNS','智慧 DNS'],
    ['线路与测速','Routes & speed tests','線路與測速'],
    ['关于与更新','About & updates','關於與更新'],
    ['全部设置','All settings','全部設定'],
    ['搜索设置','Search settings','搜尋設定'],
    ['迷你窗','Mini window','迷你視窗'],
    ['搜索','Find','搜尋'],
    ['从备份恢复','Restore from backup','從備份還原'],
    ['打开诊断','Open Diagnostics','開啟診斷'],
    ['先关闭 TUN 和系统代理。如果授权过网络服务，请在「诊断」撤销网络服务授权。','Turn off TUN and the system proxy first. If you authorized the network service, revoke its authorization in Diagnostics.','先關閉 TUN 和系統代理。如果曾授權網路服務，請在「診斷」撤銷網路服務授權。'],
    ['然后退出 HiProx，把「应用程序」中的 HiProx 移入废纸篓。本机配置与快照会保留。','Quit HiProx, then move it from Applications to the Trash. Local settings and snapshots are kept.','然後結束 HiProx，將「應用程式」中的 HiProx 移到垃圾桶。本機設定與快照會保留。'],
    ['首次使用本版本的网络服务需要管理员授权。开启 TUN 时接管网络，关闭后释放虚拟网卡。可在诊断页撤销网络服务授权。','The first use of the network service in this build requires administrator authorization. TUN takes over networking while enabled and releases its virtual interface when turned off. You can revoke authorization in Diagnostics.','首次使用此組建的網路服務需要管理員授權。啟用 TUN 時接管網路，關閉後釋放虛擬網路介面。可在診斷頁撤銷網路服務授權。'],
    ['macOS 版暂不支持此操作。','This action is unavailable on macOS.','macOS 版暫不支援此操作。'],
    ['操作失败，请检查 HiProx Core 文件。','The operation failed. Check the HiProx Core files.','操作失敗，請檢查 HiProx Core 檔案。'],
    ['检查 GitHub 正式版中的 Mac 安装包。','Check stable GitHub releases for a Mac installer.','檢查 GitHub 正式版中的 Mac 安裝套件。'],
    ['自动匹配 Mac 架构。若系统拦截，请核对来源后查看映像中的安装说明。','The download matches your Mac. If blocked, verify the source and read the instructions in the disk image.','自動比對 Mac 架構。若系統攔截，請核對來源並查看映像檔內的安裝說明。'],
    ['正在检查 Mac 更新…','Checking for Mac updates…','正在檢查 Mac 更新…'],
    ['未发现适用于此架构的更新。','No updates found for this Mac.','未找到適用此 Mac 的更新。'],
    ['发现新版本，可下载对应架构的 DMG。','A new disk image is available for this Mac.','找到新版，可下載對應架構的 DMG。'],
    ['下载校验通过，请确认更新。','Download verified. Confirm to continue.','下載驗證通過，請確認更新。'],
    ['已取消更新。','Update cancelled.','已取消更新。'],
    ['取消更新','Cancel update','取消更新'],
    ['打开安装包','Open disk image','開啟映像檔'],
    ['更新前快照','Before update','更新前快照'],
    ['将保存配置快照并将旧版复制到「下载」，恢复网络并退出。打开 DMG 后请将 HiProx 拖到「应用程序」替换。','HiProx will save a snapshot, copy the old app to Downloads, restore networking and quit. Drag HiProx from the DMG into Applications to replace it.','將儲存設定快照並複製舊版至「下載項目」，還原網路後退出。請將 DMG 中的 HiProx 拖到「應用程式」替換。']
  ]
  const html = bundle(version)
    .replace('const copy = new Map([', 'const copy = new Map([' + phrases.map(([key,en,tw])=>JSON.stringify([key,[en,tw]])).join(',') + ',')
    .replace('const textSlots = [', "const textSlots = ['#hdr .title51','#hdr .mast button','#app .app-update-entry > div:first-child > p','#app .prefpane .hint','#modal aside[data-dialog=macUninstall] :is(h2,.dialog-body > p,.dialog-actions > button)',")
    .replace("placeholder: '#app :is(#q,", "placeholder: '#app :is(#prefSearch,#q,")
    .replace(' · 安装版$/', ' · Build (\\d+)$/')
    .replace('v => [`Current version: HiProx ${v} · Installed`, `目前版本：HiProx ${v} · 安裝版`]', '(v,b) => [`Current version: HiProx ${v} · Build ${b}`, `目前版本：HiProx ${v} · Build ${b}`]')
    .replace("d.downloading?'检查中…'", "d.downloading?'取消更新'")
    .replace("btn(label,\"send('appUpdatePick')\"", "btn(label,d.downloading?\"send('appUpdateCancel')\":\"send('appUpdatePick')\"")
    .replace('!!d.downloading||appUpdatePending', '!d.downloading&&appUpdatePending')
    .replaceAll('安装并重启', '打开安装包')
    .replace('· 安装版', '· Build ' + build)
    .replace('打开最新正式发布页，自行下载 HiProx-Setup.exe，退出 HiProx 后运行安装包，可升级或修复同版本。','自动匹配 Mac 架构。若系统拦截，请核对来源后查看映像中的安装说明。')
    .replace('更新将自动重启 HiProx，网络可能短暂断开，现有配置会保留。','将保存配置快照并将旧版复制到「下载」，恢复网络并退出。打开 DMG 后请将 HiProx 拖到「应用程序」替换。')
    .replace("'quit','appUpdatePick'", "'quit','appUpdateCancel','appUpdatePick'")
    .replaceAll('WebView2', 'WebKit')
    .replaceAll("ico('windows',15)", "ico('gear',15)")
    .replaceAll("r.os||'Windows'", "r.os||'macOS'")
    .replaceAll("manual:'手动快照'", "manual:'手动快照',update:'更新前快照'")
    .replaceAll("登录 Windows 后启动", "登录 Mac 后启动")
    .replaceAll("旧版备份（仅限原 Windows 账户）", "旧版账户备份请在原设备转换")
    .replaceAll("d.elevated?'管理员':'普通用户'", "'普通用户 · TUN 按需授权'")
    .replaceAll('Windows x64', 'macOS ' + machine)
    .replaceAll('仅当前 Windows 账户可恢复加密备份。', '本机快照由钥匙串保护，密码备份可与 Windows 5.1.2 互导。')
    .replace("btn('导入旧版配置','legacyPrompt()'", "btn('从备份恢复','legacyPrompt()'")
    .replaceAll('快照仅限当前 Windows 账户', '快照仅限当前 Mac 用户')
    .replaceAll('仅当前 Windows 账户', '密码保护')
    .replaceAll('由当前 Windows 账户加密保存', '使用此 Mac 的钥匙串密钥加密保存')
    .replaceAll('使用 Windows 账户加密保存在本机', '使用钥匙串密钥加密保存在本机')
    .replaceAll('Windows 判定断网', 'macOS 判定断网')
    .replaceAll('首次安装或更新网络服务需要 Windows 授权。服务随系统启动，只有开启 TUN 时才接管网络。可在诊断页卸载。按进程名分流需使用管理员模式。', '首次使用本版本的网络服务需要管理员授权。开启 TUN 时接管网络，关闭后释放虚拟网卡。可在诊断页撤销网络服务授权。')
    .replaceAll('chrome.exe', 'Google Chrome')
    .replaceAll('填写 .exe 文件名', '填写进程名，例如 Google Chrome')
    .replace('row.process?.toLowerCase().endsWith(".exe")', 'row.process')
    .replace('!activeDialog&&e.ctrlKey&&e.key', '!activeDialog&&(e.metaKey||e.ctrlKey)&&!e.shiftKey&&!e.altKey&&e.key')
    .replace('!e.ctrlKey||!e.shiftKey', '!(e.metaKey||e.ctrlKey)||!e.shiftKey')
    .replaceAll('Ctrl + ', '⌘ + ')
  if (html.includes('row.process?.toLowerCase().endsWith(".exe")') ||
      !html.includes('!activeDialog&&(e.metaKey||e.ctrlKey)') ||
      !html.includes('row.process?`<option value="PROCESS-NAME">'))
    throw new Error('Mac process rules or shortcut adaptation missing')
  if (!build || !html.includes('· Build ' + build) ||
      !desktopUpdates.includes('MacBuild = ' + build + ';'))
    throw new Error('Mac Build mismatch')
  return html
}

if (require.main === module) fs.writeFileSync(process.argv[2], macView(process.argv[3]))
module.exports = macView
