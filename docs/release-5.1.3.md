# HiProx 5.1.3 for Windows

修复 Windows 在先开启 TUN、再启用智能 DNS 时，候选验证可能收到 TUN 的合成地址，导致国内、国外或节点 DNS 无法正确完成复核的问题。TUN 开启时，HiProx 通过 Core 验证实际 DNS 应答。规则和全局模式下，国外组通过主线路代理复核。直连模式仍走直连。智能 DNS 的内置候选在关闭 TUN 后继续使用已验证的加密解析。

本版适用于 Windows x64，包含 HiProx Core 1.2.3。请使用随本版配套发布的内核和网络服务。macOS 本次没有新版。
