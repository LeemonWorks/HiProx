# HiProx macOS 第一阶段

独立开发副本以 Windows 5.1.2 / HiProx Core 1.2.2 为基线。Mac 的 AppKit 宿主、WKWebView 桥接和打包在 `macos/`。原 Windows 工程在此副本中仅排除新增目录的默认编译项。

## 当前可用范围

- 同一份 5.1.2 Web UI。HTTPS 订阅与本地配置可以预览和确认导入。HTTPS 下载复用现有下载器，支持直接连接、经本地代理和自动方式，并可管理请求头。手动更新失败时保留旧缓存，线路明显减少或主线丢失需确认。
- 订阅缓存、界面偏好、主线路、收藏、测速预算和最近 30 天的测速历史写入本机配置。密钥存放于 macOS 钥匙串，配置文件加密后原子替换，重启使用已缓存线路。
- 导入后启动同一份 Core 的对应平台二进制。首次手动开启系统代理或 TUN 时，可一次批准本版共享网络服务。只使用系统代理时，也能直接从系统代理开关完成授权。服务设置本机 HTTP／HTTPS 代理，并在关闭或退出时恢复 HiProx 仍持有的设置。开启代理保留普通确认，复用服务时无需再次输入密码。之前通过系统授权开启的代理仍沿用其原有恢复方式。本地服务只接受已批准版本的客户端和 Core，按需交接 utun。常规开关和系统重启复用授权，更新版本后再批准一次。诊断页可撤销服务授权，或者仅授权启用一次。内核绑定回环端口，控制接口每次启动生成凭据，通过标准输入接收配置。
- 「线路」支持快速、智能、深度、基准，以及单项 TCP、首次响应和下载。下载走独立的 Core 测速选择组，遵循正文预算，取消保留已完成读数。上次结果可继续未完成或重测异常。
- 验证线路后可固定或手动切换。支持备用线路、自动策略和定时测速。
- 关闭窗口时保留 Core，菜单栏或 Dock 重开窗口。退出时取消队列并清理子进程。Mac 的红色窗口按钮、⌘W、⌘Q、WKWebView 与退出行为需要在 Mac 原生验证。

最低部署目标为 macOS 15。托管机以独立临时网卡验证 TUN 交接与退出清理。桌面授权、真实默认路由、用户钥匙串、休眠和换网仍需真机验收。密码备份与 Windows 5.1.2 交换通用配置，兼容读取旧 Mac 密码备份。设备快照、运行历史和 Windows 账户绑定备份留在本机。

「关于与更新」按 Mac 版本、Build 和本机架构匹配 GitHub 正式发布的 DMG，要求发布资产带 SHA-256 或有对应的同名 .sha256 校验文件。确认后校验映像中的应用和内核，保留旧版与配置快照，恢复网络并退出。需要手动拖入 Applications 替换。

启动参数支持 `--safe-mode`（暂停自动连接，使用修复连接恢复）、`--tray`（启动到菜单栏）、`--resume-proxy` 与 `--resume-tun`（重新验证并按需授权）。网络接管前验证主线与服务分流，代理和 TUN 运行期间每 10 秒检查接管状态。单实例互斥仅用于常规启动。

## Windows 本地验证

```powershell
dotnet run --project macos/Smoke/HiProx.PhaseOne.Smoke.csproj -c Release
dotnet run --project macos/Integration/HiProx.PhaseOne.Integration.csproj -c Release -- <已校验的5.1.2内核路径>
node --test view-test.cjs rules-test.cjs udp-risk-test.cjs
```

集成测试会以合成数据在独立临时目录启动 HiProx Core，验证三条回环代理的导入、真实测速、取消、固定与切换、首页布局和退出清理。Windows 可使用从已校验的 5.1.2 正式包提取的 `mihomo.exe`。测试退出会关闭内核和回环监听。

## 两种 Mac 开发包

在对应架构的 Mac 上准备兼容的 Xcode、.NET 10 SDK 与 macOS workload、Node 和 Go 1.26.12。Core 的构建参数参见 `core/HIPROX.md`，Darwin 工具链独立核对。打包每次从同一份 `core/` 编译单架构 Core，再构建同一份 AppKit 宿主。脚本验证宿主与 Core 的 Mach-O 架构，做本地临时签名，并直接生成架构专用 DMG 及 SHA-256。打开 DMG 可见 App、Applications 快捷入口和《安装与使用说明》。

| 主机 | 命令 | 产物 |
|---|---|---|
| Apple Silicon | `bash macos/package.sh arm64` | `macos/dist/HiProx-macOS-5.1.3-build9-arm64.dmg` |
| Intel | `bash macos/package.sh x64` | `macos/dist/HiProx-macOS-5.1.3-build9-x64.dmg` |

这两条命令是内部构建入口。CI 挂载最终 DMG，检查安装入口和说明，再从镜像复制 App 运行。自动化驱动 WKWebView 完成导入、测速取消与智能下载，检查关窗、菜单栏重开和退出清理，并重启包内 App 验证加密配置恢复。自动化使用临时密钥测试配置加密与恢复，真实钥匙串提示还需对应 Mac 上验收。Apple Silicon 和 Intel 各运行一次。报告以运行器实际系统版本为准，最低部署版本不代表已通过该系统的兼容性测试。
