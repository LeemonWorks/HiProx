# HiProx

[下载 Windows x64 安装包](https://github.com/LeemonWorks/HiProx/releases/latest/download/HiProx-Setup.exe) · [版本与校验文件](https://github.com/LeemonWorks/HiProx/releases/latest)

[English](README_EN.md) · [安装与更新](docs/installation.md) · [配置](docs/configuration.md) · [常见问题](docs/faq.md) · [更新日志](CHANGELOG.md)

HiProx 是一款 Windows x64 桌面代理管理工具。你提供订阅或线路，HiProx 负责本机代理、线路检测、分流和连接诊断。默认的稳定优先策略会保留当前线路，短时延迟升高不会触发切换。

![首页，使用示例数据](docs/images/dashboard.png)

## 第一次使用

1. 从托盘退出之前接管系统代理或 TUN 的客户端。运行统一安装包 HiProx-Setup.exe，选择可写目录。缺少 WebView2 时需要联网。
2. 在「订阅」粘贴可信订阅地址或分享链接，也可导入配置文件。先核对识别结果，再选择主线路。
3. 只给指定应用使用时，在「设置 → 代理」复制 HTTP 或 SOCKS5 地址。希望跟随系统代理的应用使用这条线路时，开启系统代理。
4. 在「线路」查看延迟与下载表现，在「连接」确认实际分流。退出时从托盘选择退出并恢复代理。

[线路和延迟](docs/images/lines.png) · [自定义端口](docs/images/port.png) · [关于与许可](docs/images/about.png) · [许可阅读器](docs/images/license.png)

截图中的线路、端口和测试结果为示例。兼容版本及限制见[安装说明](docs/installation.md)。

## 构建与参与

[内核、数据库和安装包构建](docs/SOURCES.md) · [输入文件校验值](INPUTS.sha256) · [参与贡献](CONTRIBUTING.md) · [安全报告](SECURITY.md) · [隐私说明](PRIVACY.md)

Copyright © 2026 LeemonWorks。HiProx 自有代码采用 [GPL-3.0-only](LICENSE)。分发修改版时，请遵守 GPL 对许可、修改说明和对应源码的要求。第三方组件分别遵循其原许可，详见[第三方声明](THIRD_PARTY_NOTICES.md)与[品牌说明](TRADEMARK.md)。

内核来自 [MetaCubeX/Mihomo](https://github.com/MetaCubeX/mihomo/releases/tag/v1.19.33)。IP Geolocation by [DB-IP](https://db-ip.com/)，[CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)。

## 支持作者

喜欢的话，可以在[爱发电](https://afdian.com/a/LeemonWorks)给作者加个蛋（5 元）、请杯咖啡（15 元）或加份夜宵（30 元）。赞助完全自愿，不提供节点、订阅或专属功能。周期与金额以平台确认页为准。
