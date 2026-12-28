const fs = require('node:fs')
const bundle = require('../bundle.cjs')

function macView(machine) {
  const html = bundle()
    .replace("d.downloading?'检查中…'", "d.downloading?'取消更新'")
    .replace("btn(label,\"send('appUpdatePick')\"", "btn(label,d.downloading?\"send('appUpdateCancel')\":\"send('appUpdatePick')\"")
    .replace('!!d.downloading||appUpdatePending', '!d.downloading&&appUpdatePending')
    .replaceAll('安装并重启', '打开安装包')
    .replace('· 安装版', '· Build 8')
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
    .replaceAll('快照仅限当前 Windows 账户', '快照仅限当前 Mac 用户')
    .replaceAll('仅当前 Windows 账户', '密码保护')
    .replaceAll('由当前 Windows 账户加密保存', '使用此 Mac 的钥匙串密钥加密保存')
    .replaceAll('使用 Windows 账户加密保存在本机', '使用钥匙串密钥加密保存在本机')
    .replaceAll('Windows 判定断网', 'macOS 判定断网')
    .replaceAll('首次安装或更新网络服务需要 Windows 授权。服务随系统启动，只有开启 TUN 时才接管', '每次开启 TUN 时按需授权，关闭后释放虚拟网卡。开启时接管')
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
  const plist = fs.readFileSync(require('node:path').join(__dirname, 'App/Info.plist'), 'utf8')
  const build = plist.match(/<key>CFBundleVersion<\/key>\s*<string>(\d+)<\/string>/)?.[1]
  if (!build || !html.includes('· Build ' + build) ||
      !fs.readFileSync(require('node:path').join(__dirname, 'Session/DesktopUpdates.cs'), 'utf8').includes('MacBuild = ' + build + ';'))
    throw new Error('Mac Build mismatch')
  return html
}

if (require.main === module) fs.writeFileSync(process.argv[2], macView(process.argv[3]))
module.exports = macView
