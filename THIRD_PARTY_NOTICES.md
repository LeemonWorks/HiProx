# HiProx 4.1.0 · 第三方组件与致谢

Copyright © 2026 LeemonWorks. HiProx 自有程序采用 GNU GPL 第 3 版（GPL-3.0-only）。第三方作品保留各自的版权和许可。应用内可在「设置 → 关于 HiProx」选择许可原文。源码中的所有路径均以项目根目录为起点。

## 代理与数据

- Mihomo v1.19.33 · MetaCubeX 与贡献者 · GPL v3，见 LICENSE。独立进程，通过本机控制接口通信。未修改上游二进制，仅解压并重命名。官方文件 mihomo-windows-amd64-v1-v1.19.33.zip，来自 https://github.com/MetaCubeX/mihomo/releases/tag/v1.19.33 。
- 对应源码与构建脚本随交付提供在 mihomo-1.19.33-source.zip，或从 https://github.com/MetaCubeX/mihomo/tree/3f27ef39f8c96bbfbc8b0b9bb10f5c9ef60149d8 获取。完整性信息见 docs/SOURCES.md。
- IP Geolocation by DB-IP · https://db-ip.com/ 。使用 DB-IP IP to Country Lite，2026 年 12 月版，https://db-ip.com/db/download/ip-to-country-lite 。数据库按 CC BY 4.0 提供，https://creativecommons.org/licenses/by/4.0/ 。仅解压并重命名为 Country.mmdb，内容未修改。国家或地区为估算值。DB-IP 不为 HiProx 背书。
- MaxMind.Db 5.3.0 为 MMDB 格式读取库，Apache-2.0，见 licenses/MaxMind.Db.txt。本版不分发 GeoLite2 数据。

## 桌面应用

- QRCoder 1.9.0 · MIT · vendor/QRCoder/LICENSE.txt · https://github.com/codebude/QRCoder
- jsQR 1.4.0 · Apache-2.0 · vendor/jsQR-LICENSE.txt · https://github.com/cozmo/jsQR
- YamlDotNet 16.3.0 · MIT · licenses/YamlDotNet.txt · https://github.com/aaubry/YamlDotNet
- Newtonsoft.Json 13.0.4 · MIT · licenses/Newtonsoft.Json.txt · https://github.com/JamesNK/Newtonsoft.Json
- .NET Runtime 与 Windows Desktop 8.0.15、6.0.36 · .NET Foundation 及贡献者。原始许可、第三方声明见 licenses/NET-*、Desktop-* 和相关 notices 文件。System.Text.Json、System.Text.Encodings.Web、ProtectedData、Unsafe、Registry 等由微软与 .NET 贡献者提供，保留随包许可。精确依赖见 packages.lock.json、packages.legacy.lock.json。https://github.com/dotnet/core/blob/main/license-information.md
- Microsoft.Web.WebView2 SDK 1.0.2903.40、1.0.1518.46 · Microsoft Corporation · licenses/WebView2-*.txt。微软 Evergreen 引导程序和由微软提供的运行时适用各自条款。https://developer.microsoft.com/microsoft-edge/webview2/
- Velopack / vpk 1.2.161 · MIT · vendor/Velopack-LICENSE.txt、licenses/Velopack-vendor.txt · https://github.com/velopack/velopack
- NSIS 3.0.4.1 · licenses/NSIS.txt · https://nsis.sourceforge.io/License 。构建工具取自 electron-builder-binaries，未修改安装引擎。

## 图标

站点图标取自 SVG Logos（Gil Barbara，@iconify-json/logos 1.2.21）和 Simple Icons，见 vendor/sites.json、bundle.cjs。图标集合按 CC0 提供，具体商标权仍归品牌方。仅用于识别对应服务，无合作或背书关系。
https://github.com/gilbarbara/logos
https://github.com/simple-icons/simple-icons
https://creativecommons.org/publicdomain/zero/1.0/
