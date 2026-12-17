## HiProx 4.5.0 · 线路稳定性与出口检测

Windows x64 用户请下载 **[HiProx-Setup.exe](https://github.com/LeemonWorks/HiProx/releases/download/v4.5.0/HiProx-Setup.exe)**。使用前请自备订阅或线路。安装包未签名，下载后可用 SHA256SUMS.txt 核对文件。

- **连接恢复**　HiProx Core 1.2.0 为 AnyTLS 按流匹配确认包，动态调整等待时间。Hysteria2 在部分开流错误时最多重试一次，不重放业务请求。
- **出口检测**　区分同节点换 IP、IPv4/IPv6 切换、切换线路与观测中断。出口发生变化只提示，不触发自动换线。
- **日常操作**　线路卡片按窗口宽度排列。点击底栏可查看内核版本、复制本机代理地址或打开活动连接。修复部分连接缺少 IP 时页面无法显示的问题。

从 4.1 升级建议先导出备份，然后运行安装包。新备份使用 `.hiprox`，仍可读取 `.proxyhelm` 和 `.leemon`。TUN 网卡更名为 **HiProx TUN**，按网卡名配置的规则请同步检查。更新内核时连接会短暂中断。

如果 HiProx 帮你少折腾了一点，欢迎给[项目](https://github.com/LeemonWorks/HiProx)点颗 Star，或把项目链接分享给需要的朋友。欢迎在 [Discussions](https://github.com/LeemonWorks/HiProx/discussions) 分享使用体验。请勿公开订阅地址或凭据。

## English

Download **HiProx-Setup.exe** for Windows x64. Bring your own subscription or proxy. The installer is unsigned. Check its hash against SHA256SUMS.txt.

HiProx Core 1.2.0 improves AnyTLS acknowledgement handling and retries selected Hysteria2 stream failures once before sending application data. Exit checks now distinguish address changes, IPv4/IPv6 transitions and monitoring gaps. The status bar offers shortcuts to runtime details, the local proxy address and active connections.

Back up your settings before upgrading from 4.1. Older backups remain readable. Check rules that refer to the renamed **HiProx TUN** adapter. Updating the core briefly interrupts connections.

If HiProx helps you, please star the repository or share it with a friend. Feedback is welcome in [Discussions](https://github.com/LeemonWorks/HiProx/discussions).
