## 4.5.1 · 改进在线更新

**应用 4.5.1 · HiProx Core 1.2.0 未变 · 基于 Mihomo 1.19.33**

- 标准版和兼容版优先检查 GitHub 正式发布页的更新清单。连接失败时再尝试 GitHub API，减少对匿名 API 配额的依赖。
- 设置页提供「重试更新」和「手动下载」。分别提示限流、超时、校验失败和已是最新版。
- 标准版下载后需要确认才会重启安装。兼容版通过统一安装包更新。重启会短暂断开连接。

**从 4.5.0 升级**　旧客户端仍通过 GitHub API 检查更新。若提示无法获取更新，请直接下载 [HiProx-Setup.exe](https://github.com/LeemonWorks/HiProx/releases/download/v4.5.1/HiProx-Setup.exe)，退出旧版后运行。可保留原配置，也可用同版本安装包修复。安装包未签名，可对照 SHA256SUMS 校验。使用 TUN 时请用同一用户的管理员权限运行向导。

## English

This release updates the app only. HiProx Core 1.2.0 is unchanged and remains based on Mihomo 1.19.33.

HiProx now checks the latest release feed first and falls back to the GitHub API on connection errors. Settings adds retry and manual download options, with clearer messages for rate limits, timeouts and checksum failures.

If 4.5.0 cannot reach the GitHub API, download **HiProx-Setup.exe**, exit the old app and run the installer. The same installer can repair an existing installation of this version. Restarting briefly interrupts connections. The installer is unsigned. Verify it against SHA256SUMS.
