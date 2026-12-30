**HiProx 是适用于 Windows 和 macOS 的免费开源代理客户端。** 选线路时，可以把几份订阅放在一起测。开会或远程写代码时，默认的「稳定优先」不会因为延迟短暂升高就换线。

自备订阅或线路即可使用，无需注册 HiProx 账号。

**[下载 Windows x64 安装包](https://github.com/LeemonWorks/HiProx/releases/latest/download/HiProx-Setup.exe)** · [官网与使用文档](https://leemonworks.github.io/HiProx/) · [版本与校验文件](https://github.com/LeemonWorks/HiProx/releases/latest)

**HiProx 正式登陆 macOS。** 导入已有订阅、比较线路、开启系统代理，也可以用加密备份保存配置。Apple Silicon 和 Intel 都有对应的安装包。

**macOS 5.1.3 Build 10** · 需要 macOS 15 或更新版本。在苹果菜单 → 关于本机查看芯片或处理器，再下载对应的 DMG。

| Mac 芯片 | 安装包 | 校验文件 |
| --- | --- | --- |
| Apple Silicon（Apple 芯片） | [下载 ARM64 DMG](https://github.com/LeemonWorks/HiProx/releases/download/v5.1.3/HiProx-macOS-5.1.3-build10-arm64.dmg) | [ARM64 SHA-256](https://github.com/LeemonWorks/HiProx/releases/download/v5.1.3/HiProx-macOS-5.1.3-build10-arm64.dmg.sha256) |
| Intel 处理器 | [下载 x64 DMG](https://github.com/LeemonWorks/HiProx/releases/download/v5.1.3/HiProx-macOS-5.1.3-build10-x64.dmg) | [x64 SHA-256](https://github.com/LeemonWorks/HiProx/releases/download/v5.1.3/HiProx-macOS-5.1.3-build10-x64.dmg.sha256) |

核对 SHA-256 后，将 HiProx 从 DMG 拖入「应用程序」。首次打开若被 macOS 拦截，请查看 DMG 内的安装说明。

[模拟一次线路故障](https://leemonworks.github.io/HiProx/#stable) · [试选 99 条模拟线路](https://leemonworks.github.io/HiProx/#features) · [查看 5.1.3 完整发布说明](https://github.com/LeemonWorks/HiProx/releases/tag/v5.1.3)

- **macOS 首发 · 5.1.3 Build 10**。支持 Apple Silicon 和 Intel，内置 HiProx Core 1.2.2。[官网下载区](https://leemonworks.github.io/HiProx/#macos)
- **Windows 5.1.3**。修复开启 TUN 后的智能 DNS 复核，并在关闭 TUN 后沿用已验证的加密解析。[Windows SHA-256 校验文件](https://github.com/LeemonWorks/HiProx/releases/download/v5.1.3/SHA256SUMS)

[![最新版本](https://img.shields.io/github/v/release/LeemonWorks/HiProx)](https://github.com/LeemonWorks/HiProx/releases/latest)
[![Windows x64 安装包累计下载量](https://img.shields.io/github/downloads/LeemonWorks/HiProx/HiProx-Setup.exe?label=Windows%20x64%20downloads&displayAssetName=false)](https://github.com/LeemonWorks/HiProx/releases)
[![Apple Silicon Build 10 下载量](https://img.shields.io/github/downloads/LeemonWorks/HiProx/v5.1.3/HiProx-macOS-5.1.3-build10-arm64.dmg?label=Mac%20ARM64%20downloads&displayAssetName=false)](https://github.com/LeemonWorks/HiProx/releases/tag/v5.1.3)
[![Intel Mac Build 10 下载量](https://img.shields.io/github/downloads/LeemonWorks/HiProx/v5.1.3/HiProx-macOS-5.1.3-build10-x64.dmg?label=Mac%20Intel%20downloads&displayAssetName=false)](https://github.com/LeemonWorks/HiProx/releases/tag/v5.1.3)
[![GitHub Stars](https://img.shields.io/github/stars/LeemonWorks/HiProx)](https://github.com/LeemonWorks/HiProx/stargazers)
[![许可证：GPL-3.0-only](https://img.shields.io/badge/license-GPL--3.0--only-blue)](LICENSE)

[English](README_EN.md) · [安装与更新](docs/installation.md) · [配置](docs/configuration.md) · [常见问题](docs/faq.md) · [更新日志](CHANGELOG.md) · [社区讨论](https://github.com/LeemonWorks/HiProx/discussions)

## 什么时候会换线？

| 你想怎么用 | 在 HiProx 里怎么选 |
| --- | --- |
| 正在开会，延迟突然升高 | 默认用**稳定优先**。连续确认失败达到阈值（默认 3 轮）后，先复测当前线路。仍然失败，再验证备用线路，通过才切换。原线路恢复后不会自动切回。 |
| 想试试另一条线路 | 点**切换**。换到另一条线路会解除原固定，继续沿用当前策略。 |
| 只想自己决定何时换线 | 在详情里**固定主线**，或选择手动模式。线路故障时，也需要你自己切换。 |

同一条线路的出口 IP 仍可能被服务商更换。实际换线时，已有连接可能中断。

## HiProx Core 1.2.3 · 节点测得通，应用为什么还上不了网？

举个例子，DNS 缓存里还有旧答案，即使解析器已经失效，查询也可能显示成功。HiProx Core 基于 [Mihomo 1.19.33](https://github.com/MetaCubeX/mihomo/tree/v1.19.33) 开发，新增了绕过本地缓存的复核接口。平时访问网站仍然使用缓存。

1. **查解析。** 客户端用三个公开域名复核节点解析器，至少两个通过才认可。
2. **测主线。** 通过内核探测当前主线路是否可用。
3. **验应用。** 开启 TUN 时，HiProx 还会发送不指定代理的 HTTPS 请求，确认它实际经过虚拟网卡。验证失败就撤销本次切换。

检查通过只说明测试路径可用，具体网站仍可能限制访问。首次安装网络服务需要授权，之后普通账户可开关 TUN。按进程名分流仍需管理员模式。

[解析源码](core/dns/resolver.go) · [TUN 检查](engine/Modes.cs) · [应用请求](TunService.cs)

**内核还做了哪些改进**

- **Hysteria2** · 新建 QUIC 流遇到空闲超时、无状态重置或流数达到上限时，最多重试一次，不重发已写入的数据。
- **AnyTLS** · 根据近期响应动态调整确认等待时间。复用会话开流失败时，若请求仍有效，尝试新建一次会话。
- **双栈网络** · 调整 IPv4 和 IPv6 的回退时机，连接成功后及时取消多余的拨号。

[内核源码](core/) · [改动记录与构建方法](core/HIPROX.md)

## 延迟更低，下载就更快吗？

远程操作看响应，拉取大型依赖还要看下载速度。先跨订阅勾选候选线路，看看预计用量，再决定测哪几条。拿不准时，打开线路详情，对照最近 30 天的延迟、下载速度和成功率。排序不会切换当前线路。

延迟取成功样本的中位数。下载测速通过被测线路传输数据，会消耗流量。网络波动和测速源限流都可能影响读数。

![HiProx 5.1 线路列表，模拟数据](docs/images/routes51.png)

| 你想做什么 | 具体操作 |
| --- | --- |
| 一屏看更多线路 | 选紧凑列表。想比较协议和测速数据，换成卡片。 |
| 比较不同订阅 | 筛选后选前 N 条，再换一个订阅继续选。开始前查看已选与隐藏数量、下载预算。 |
| 找回常用线路 | 添加备注，用原名或备注搜索。打开详情查看最近 30 天的本地测速历史。 |
| 速度不稳定 | 先看结果是否标为参考值。弱网、测速源限流都可能影响结果，建议换时段复测。 |

[查看测试范围与限制](docs/release-5.1.2.md) · [测速口径、流量预算与分流设置](docs/configuration.md)

## 平时少点几下，出问题时有处查

- **想把常用信息放在眼前？** 点首页右上角「调整首页」，排列线路质量、实时流量等组件。常用网站横排每组 6 个，可置顶、拖动排序，用滚轮、拖动、箭头或分页点切换。
- **订阅更新后，原来的备注还在吗？** 手动更新先看增减，自动更新遇到节点骤减等异常时保留原缓存。节点改名后，连接配置能唯一匹配才迁移备注、收藏和排除标记。
- **应用到底走了哪条线？** 在「连接」查规则和实际去向，在「诊断」查出口与 UDP，必要时使用「修复连接」。启动异常可用 `--safe-mode` 暂停自动连接。
- **数据保存在哪里？** 核心配置和主动测速历史由当前 Windows 账户的 DPAPI 保护。[查看本地存储及网络请求说明](PRIVACY.md)。

| 想做什么 | 在 HiProx 里怎么做 |
| --- | --- |
| 比较多条线路 | 并发扫延迟，或用深度测速队列逐条测标准延迟、完整首次响应和下载速度。定时下载默认关闭，手动与自动下载各有正文预算。 |
| 更新订阅 | 自动识别订阅名称和适配 UA，可自定义请求头并选择直连或代理。更新异常时可保留旧缓存，手动预览差异。 |
| 管理 DNS | 可选智能 DNS，为国内域名、默认组（如国外域名）和节点域名分别优选解析器。默认关闭，不修改系统网卡 DNS。 |
| 按应用或网站分流 | 用系统代理或 TUN 接入流量，再选择自定义规则或全局模式。 |
| 给开发工具固定端口 | HTTP 和 SOCKS5 共用本机端口，可自动分配，也可检查冲突后手动固定并复制地址。 |

## 第一次使用

1. 从托盘退出之前接管系统代理或 TUN 的客户端。运行统一安装包 HiProx-Setup.exe，选择可写目录。缺少 WebView2 时需要联网。
2. 在「订阅」粘贴可信订阅地址或分享链接，也可导入配置文件。先核对识别结果，再选择主线路。
3. 只给指定应用使用时，在「设置 → 代理」复制 HTTP 或 SOCKS5 地址。希望跟随系统代理的应用使用这条线路时，开启系统代理。
4. 在「线路」查看延迟，打开节点详情可单独测下载速度，并查看最近 30 天的本地主动测速历史。在「连接」确认实际分流。退出时从托盘选择退出并恢复代理。

兼容版本和验证范围见[安装说明](docs/installation.md)。

## 界面实览

Windows 11 虚拟机截图，线路与读数为示例。点击图片放大。

<details>
<summary>从首页到多选测速 · 操作演示</summary>

![从首页到多选测速 · 操作演示](docs/images/tour51.gif)

</details>

| 首页 | 深色模式 |
| --- | --- |
| ![Dashboard](docs/images/home51.png) | ![Dark](docs/images/dark51.png) |
| ![Cards](docs/images/cards51.png) | ![Multi-select](docs/images/select51.png) |

如果 HiProx 让你少折腾了一点，欢迎点颗 **⭐ Star**，也请帮忙把[项目主页](https://github.com/LeemonWorks/HiProx)分享给需要的朋友。[取用截图和中英文介绍](docs/promotion.md)

## 🚀 未来计划

HiProx 目前专注于 Windows。以后，我也想把它带到更多设备上。

- 🪟 **Windows** — 持续更新和优化
- 🤖 **Android** — 下一步优先考虑
- 🍎 **macOS** — 已发布 Apple Silicon 与 Intel 版本
- 🐧 **Linux** — 评估可行性
- 📱 **iOS** — 留待未来探索

一个人的精力有限，但想做的事情还有很多。其他平台暂时没有确定的发布时间。

如果你也期待在更多设备上用到 HiProx，欢迎点个 **⭐ Star**、分享给朋友，或者到[建议区](https://github.com/LeemonWorks/HiProx/discussions/categories/ideas)聊聊你最期待哪个平台、想用它做什么。

**你们的每一颗 Star、每一条反馈、每一次支持，都是我继续折腾下去的动力。❤️**

> Android 版什么时候有？说不定就差你这一颗 Star 了。👀

## 💬 反馈与建议

HiProx 还在不断成长，难免会有考虑不周和做得不够好的地方。

如果你在使用过程中有疑问，欢迎到[问答区](https://github.com/LeemonWorks/HiProx/discussions/categories/q-a)提问。如果觉得某个功能不够方便、某个设计不够合理，或者有一些有趣的新想法，也欢迎到[建议区](https://github.com/LeemonWorks/HiProx/discussions/categories/ideas)聊聊。遇到能复现的 Bug，欢迎到 [GitHub Issues](https://github.com/LeemonWorks/HiProx/issues) 告诉我。

我会认真阅读每一条反馈，虚心听取大家的意见，在能力和时间允许的范围内，尽最大努力改进和完善。

**一个人的想法总是有限的，期待和大家一起把 HiProx 做得更好。❤️**

> 不用客气，大胆吐槽。说不定你的一个小建议，就是下个版本的新功能。👀

## 构建与参与

[内核、数据库和安装包构建](docs/SOURCES.md) · [输入文件校验值](INPUTS.sha256) · [参与贡献](CONTRIBUTING.md) · [安全报告](SECURITY.md) · [隐私说明](PRIVACY.md)

Copyright © 2026 LeemonWorks。HiProx 自有代码采用 [GPL-3.0-only](LICENSE)。分发修改版时，请遵守 GPL 对许可、修改说明和对应源码的要求。第三方组件分别遵循其原许可，详见[第三方声明](THIRD_PARTY_NOTICES.md)与[品牌说明](TRADEMARK.md)。

使用 [HiProx Core 1.2.3](https://github.com/LeemonWorks/HiProx/blob/v5.1.3/core/HIPROX.md)，基于 [MetaCubeX/Mihomo](https://github.com/MetaCubeX/mihomo/releases/tag/v1.19.33)。IP Geolocation by [DB-IP](https://db-ip.com/)，[CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)。

## 支持作者

喜欢的话，可以在[爱发电](https://afdian.com/a/LeemonWorks)或[面包多](https://mbd.pub/o/m/HiProx)给作者加个蛋（5 元）、请杯咖啡（15 元）或加份夜宵（30 元），也可以扫下方微信 / 支付宝赞赏码。赞助完全自愿，不提供节点、订阅或专属功能。周期与金额以平台确认页为准。

| 微信 | 支付宝 |
|---|---|
| ![微信赞赏码](docs/images/wechat-reward-qr.png) | ![支付宝收款码](docs/images/alipay-reward-qr.png) |
