# 4.1.0 构建输入

在 Windows x64 上使用 .NET SDK 8.0.408、Node.js 22 或更新版本、PowerShell 7、NSIS 3.0.4.1、vpk 1.2.161。C# 依赖由 packages.lock.json 与 packages.legacy.lock.json 固定。项目源码包与内核源码包分别提供。发布安装程序时，应在同一下载页免费提供匹配源码和构建脚本，保持对应版本可下载。

## 内核

[Mihomo 官方发行](https://github.com/MetaCubeX/mihomo/releases/tag/v1.19.33) 的 [Windows amd64 v1 压缩包](https://github.com/MetaCubeX/mihomo/releases/download/v1.19.33/mihomo-windows-amd64-v1-v1.19.33.zip)。压缩包 SHA-256 与 GitHub Release 的 digest 一致。

    fb0b960eff568459502d4ebe53e9cca203053d86ec9024fe935f19615d74d9aa

解压 mihomo-windows-amd64-v1.exe，命名为 vendor/mihomo.exe。没有修改可执行文件。上游 [提交 3f27ef39](https://github.com/MetaCubeX/mihomo/tree/3f27ef39f8c96bbfbc8b0b9bb10f5c9ef60149d8) 对应标签 v1.19.33。随附源码归档来自 [GitHub codeload](https://codeload.github.com/MetaCubeX/mihomo/zip/refs/tags/v1.19.33)，已核对归档中的提交号。构建参数与依赖见该归档内的 Makefile、.github/workflows 和 go.mod。未作逐字节复现上游构建的声明。

## IP 国家库

[DB-IP IP to Country Lite](https://db-ip.com/db/download/ip-to-country-lite)，2026-12，CC BY 4.0。将 [原始 gzip](https://download.db-ip.com/free/dbip-country-lite-2026-12.mmdb.gz) 解压到 vendor/Country.mmdb。官网列出的解压后 SHA-1 为 4b021e5c70e810a04ef3eee0eafe85b4b232dd9c。月份链接可能失效，离线构建可使用本版本随附的 inputs.zip 中已核验的文件。更换月份时同步校验值和归属信息。

## 安装包

解压 HiProx-4.1.0-inputs.zip 到源码根目录。或按上面步骤准备文件，再从微软获取 [Evergreen Bootstrapper](https://go.microsoft.com/fwlink/p/?LinkId=2124703)。构建会检查微软签名。NSIS 可从 [electron-builder-binaries](https://github.com/electron-userland/electron-builder-binaries/releases/download/nsis-3.0.4.1/nsis-3.0.4.1.7z) 获取。

    ./build.ps1 -NsisPath "C:/tools/nsis/makensis.exe" -WebBootstrapper ./MicrosoftEdgeWebview2Setup.exe

只向用户提供 dist/HiProx-Setup.exe。标准版更新还需要同一版本的 full.nupkg 和 releases.win.json。兼容版检查统一安装包。禁止在发布目录放入测试数据、真实配置、订阅地址或签名密钥。
