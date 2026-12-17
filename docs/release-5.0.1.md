# HiProx 5.0.1 正式版 / Stable Release

[简体中文](#简体中文) · [English](#english) · [GitHub Releases](https://github.com/LeemonWorks/HiProx/releases/latest)

## 简体中文

这是 5.0 系列首个公开安装包。已核对发行工具链和内核校验值。v5.0.0 仅保留源码标签。

**Windows x64 · HiProx Core 1.2.1（基于 Mihomo 1.19.33）**

- **稳定优先仍是默认策略。** 延迟波动不会触发换线。默认连续三轮确认失败后先复测原线路，仍失败才验证备用；切换成功后，原线路恢复也不自动回切。也可手动选线，或选择综合、速度、延迟优先。
- **测速与历史。** 批量扫延迟优先处理可见线路；深度测速逐条测标准延迟、完整首次响应和下载。标准延迟测三次，显示成功次数和成功样本的中位数。主动延迟结果有效 10 分钟，下载结果有效 6 小时；低置信、失败和过期的下载样本不用于选线。主动测速按日汇总延迟、有效下载速度和成功率，在本机可查看最近 30 天。
- **定时下载默认关闭。** 可选每 1、3 或 6 小时；开启后默认只测当前主线路，另行启用自动候选后，程序最多再选三条健康线路。自动测试每条最多读取 8 MiB 正文，每日默认共 100 MiB，UTC 零点重置。手动单项或整队使用独立预算，默认 8 MiB，队列按线路数平分；握手和协议开销另计。
- **订阅兼容。** 自动命名并保留手动备注，支持 UA（User-Agent）适配、自定义请求头和自动、直连或代理下载。自动更新检测到节点骤减、关键节点缺失或协议整体变化时保留原缓存，可手动预览后确认。跨源跳转默认关闭，允许后也不会向新来源继续发送自定义请求头。
- **智能 DNS 默认关闭。** 启用后为国内域名、其他域名（默认组）和代理节点域名分别优选解析器，支持 UDP、TCP、DoH 和 DoT；局域网沿用系统解析，不改 Windows 网卡 DNS。HiProx Core 1.2.1 可分别复核直连、默认和节点解析器，并修复 AnyTLS 关闭与会话复用的竞态。
- **规则、诊断与界面。** 新增进程和域名关键词匹配、远程规则集、网站阶段耗时和多线路对照、一键诊断与 DNS 出口对照。新增首次使用引导、旧配置差异预览和启动失败重试，更新托盘选线、迷你窗和深色模式。

**安装与升级：** 从 [GitHub 正式发布页](https://github.com/LeemonWorks/HiProx/releases/latest) 确认版本，下载统一安装包 `HiProx-Setup.exe`，并对照随附校验文件。升级前可导出加密备份；若在线更新失败，从托盘退出旧版后运行新版安装包。升级沿用安装位置和设置，替换内核会短暂中断连接。旧系统安装和 TUN 尚待实机验证。

[安装与更新](installation.md) · [配置指南](configuration.md) · [隐私说明](../PRIVACY.md) · [完整更新日志](../CHANGELOG.md)

## English

This is the first public installer in the 5.0 series. We verified the core checksum against the pinned release toolchain. The v5.0.0 tag is source-only.

**Windows x64 · HiProx Core 1.2.1 (based on Mihomo 1.19.33)**

- **Stability first remains the default.** Latency spikes don’t trigger a switch. After three consecutive confirmed failures, HiProx retests the current route and verifies a backup if it still fails. After switching, it stays on the new route when the old one recovers. Manual, overall quality, download speed, and latency modes are also available.
- **Tests and history.** Parallel latency scans prioritize routes on screen. The in-depth queue tests standard latency, full first response, and download speed on each route. Standard latency runs three probes and shows the success count and the median of successful samples. On-demand latency results are valid for 10 minutes; download results for six hours. Low-confidence, failed, and expired download samples aren’t used for route selection. Local history shows up to 30 days of daily test summaries for latency, valid download speed, and success rate.
- **Scheduled downloads are off by default.** Choose a one-, three-, or six-hour interval. Only the current main route is tested unless you also allow HiProx to test up to three healthy candidates. Automatic tests read up to 8 MiB of response body per route and default to a shared 100 MiB daily allowance that resets at midnight UTC. A manual test or queue has a separate 8 MiB default budget, split evenly across the routes in a queue. Handshakes and other protocol overhead are extra.
- **Subscription compatibility.** HiProx detects names while preserving manual labels, adapts the User-Agent, and supports custom headers and automatic, direct, or proxied downloads. Automatic updates keep the cached subscription if nodes drop sharply, key routes disappear, or the protocol mix changes completely. You can preview and confirm those changes manually. Cross-origin redirects are blocked by default; opting in does not forward custom headers to the new origin.
- **Smart DNS is off by default.** It selects separate resolvers for domestic domains, other domains (the default group), and proxy hostnames. It supports UDP, TCP, DoH, and DoT, keeps LAN names on system DNS, and does not change Windows adapter DNS settings. HiProx Core 1.2.1 verifies the direct, default, and proxy-hostname resolvers separately and fixes a race between closing an AnyTLS stream and reusing its session.
- **Rules, diagnostics, and UI.** Adds process and domain-keyword matching, remote rule sets, per-stage website timings, comparisons across routes, one-click diagnostics, and DNS egress comparison. It also adds first-run guidance, a preview for importing legacy settings, and startup retry, with updates to tray route selection, the mini window, and dark mode.

**Install or upgrade:** Check the version on the [official GitHub Releases page](https://github.com/LeemonWorks/HiProx/releases/latest), download `HiProx-Setup.exe`, and verify it against the published checksums. You can export an encrypted backup before upgrading. If the in-app update fails, exit the old version from the tray and run the new installer. Upgrades keep the existing install location and settings; replacing the core briefly interrupts connections. Legacy Windows installation and TUN still need testing on physical machines.

[Installation](installation.md) · [Configuration](configuration.md) · [Privacy](../PRIVACY.md) · [Full changelog](../CHANGELOG.md)
