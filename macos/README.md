# HiProx macOS 第一阶段

独立开发副本以 Windows 5.1.2 / HiProx Core 1.2.2 为基线。Mac 的 AppKit 宿主、WKWebView 桥接和打包在 `macos/`。原 Windows 工程在此副本中仅排除新增目录的默认编译项。

## 当前可用范围

- 同一份 5.1.2 Web UI。粘贴节点链接或配置、选本地文件、预览和确认导入。Mac 使用同一份 `ImportCodec.cs`。导入结果和首页组件设置保留在本次会话，重新导入会替换线路。
- 导入后启动同一份 Core 的对应平台二进制。系统代理、TUN、网卡 DNS 与路由保持原状。内核绑定回环端口，控制接口每次启动生成凭据，通过标准输入接收配置。
- 「线路」内的延迟测试和取消使用真实 Core 请求。保留已完成结果，取消后停止剩余派发。阶段一用串行延迟队列，Windows 完整动态并发和下载测速仍待迁移。
- 验证线路后可固定或手动切换。手动切换解除上一次固定，阶段一使用手动策略。
- 关闭窗口时保留 Core，菜单栏或 Dock 重开窗口。退出时取消队列并清理子进程。Mac 的红色窗口按钮、⌘W、⌘Q、WKWebView 与退出行为需要在 Mac 原生验证。

远程 HTTPS 订阅下载、数据持久化、下载测速、自动选线及系统代理/TUN 授权属于后续阶段。最低部署系统在开发包内暂设 macOS 15，仍待正式支持范围确认。

## Windows 本地验证

```powershell
dotnet run --project macos/Smoke/HiProx.PhaseOne.Smoke.csproj -c Release
dotnet run --project macos/Integration/HiProx.PhaseOne.Integration.csproj -c Release -- <已校验的5.1.2内核路径>
node --test view-test.cjs rules-test.cjs udp-risk-test.cjs
```

集成测试会以合成数据在独立临时目录启动 HiProx Core，验证三条回环代理的导入、真实测速、取消、固定与切换、首页布局和退出清理。Windows 可使用从已校验的 5.1.2 正式包提取的 `mihomo.exe`。测试退出会关闭内核和回环监听。

## 两种 Mac 开发包

在对应架构的 Mac 上准备兼容的 Xcode、.NET 10 SDK 与 macOS workload、Node 和 Go 1.26.12。Core 的构建参数参见 `core/HIPROX.md`，Darwin 工具链独立核对。打包每次从同一份 `core/` 编译单架构 Core，再构建同一份 AppKit 宿主。脚本验证宿主与 Core 的 Mach-O 架构，做本地临时签名，并生成架构专用 ZIP 及 SHA-256。

| 主机 | 命令 | 产物 |
|---|---|---|
| Apple Silicon | `bash macos/package.sh arm64` | `macos/dist/HiProx-macOS-5.1.2-phase1-arm64.zip` |
| Intel | `bash macos/package.sh x64` | `macos/dist/HiProx-macOS-5.1.2-phase1-x64.zip` |

这两条命令是第一阶段内部构建入口。CI 解包最终制品，先检查 WKWebView 首帧，再用合成回环配置驱动包内界面完成导入、实际测速取消、AppKit 关窗与菜单栏重开，并检查应用菜单退出后 Core PID 和监听端口消失。Intel 同一 ZIP 还会在 macOS 15 原生运行器执行这些检查。
