# HiProx · 分享素材 / Media kit

[宣传图 / Cover](images/hiprox51.svg) · [首页 / Dashboard](images/home51.png) · [线路 / Routes](images/routes51.png) · [端口 / Port](images/port.png)

截图和交互演示使用示例数据。Screenshots and interactive demos use sample data.

## 中文短帖

**选线可以多比较，开会时别因为延迟抖一下就换线。**

HiProx 是免费开源的 Windows x64 代理客户端。默认稳定优先，当前线路连续失败时先复测，再验证备用。想下载大文件，可以跨订阅挑几条线路，比完延迟和下载速度再切换。需自备订阅或线路。

[模拟一次主线中断](https://leemonworks.github.io/HiProx/#stable) · [GitHub](https://github.com/LeemonWorks/HiProx)

## 中文技术社区

**节点测速有响应，为什么浏览器还是打不开网页？**

在 HiProx 的一次 Windows 11 虚拟机测试中，同一组 6 条线路，开启 TUN 前都能测出延迟，开启后只剩 4 条有响应。更容易漏掉的是，原先用来检查 DNS 的域名仍能解析，换两个域名却都超时。关闭 TUN 后，6 条线路又都有了延迟读数。

这个现象提醒我，拿到一个 DNS 答案、节点能响应和应用能访问网站，是三个需要分别验证的问题。

HiProx Core 1.2.2 基于 Mihomo 1.19.33。它允许客户端在复核时跳过本地缓存。检查节点解析器时，客户端会查询三个公开域名，至少两个通过才认可。正常浏览仍使用缓存。

开启 TUN 时，客户端还会检查主线路，再发送不指定代理的 HTTPS 请求，核对路由是否经过虚拟网卡。验证失败就撤销这次切换。测试网站能访问，也不代表每个目标网站都会放行。

HiProx 免费开源，面向 Windows x64，需自备订阅或线路。以上是一次排查过程，各网络、线路和测试时段的表现会不同。

[查看内核实现](https://github.com/LeemonWorks/HiProx/blob/main/core/HIPROX.md) · [安装包与校验文件](https://github.com/LeemonWorks/HiProx/releases/latest)

## Short post

**Compare routes before you switch. Keep the one that works through a latency spike.**

HiProx is a free, open-source proxy client for Windows x64. Select routes across subscriptions, compare latency and download speed, and check 30 days of local test history. Bring your own subscription or proxy.

[Simulate a failure](https://leemonworks.github.io/HiProx/#stable) · [GitHub](https://github.com/LeemonWorks/HiProx)

## Technical community post

**The proxy responds. Can the browser actually get through?**

In one Windows 11 VM test, all six routes returned latency readings before TUN was enabled. With TUN on, only four did. The usual DNS check still passed, but two other hostnames timed out. Once TUN was off, all six routes responded again.

A cached answer can hide a DNS failure. HiProx Core 1.2.2, based on Mihomo 1.19.33, lets the client bypass the local cache during explicit checks. The proxy-hostname resolver must pass at least two of three public hostname checks. Normal requests still use the cache.

When enabling TUN, HiProx checks the active route and sends an HTTPS request without an explicit proxy. It verifies that traffic goes through the virtual adapter and rolls back if activation fails. A successful test only establishes access to the test endpoint.

HiProx is open source for Windows x64. Bring your own subscription or proxy. This example describes one debugging session. Results vary by network.

[Core changes](https://github.com/LeemonWorks/HiProx/blob/main/core/HIPROX.md) · [Installer and checksums](https://github.com/LeemonWorks/HiProx/releases/latest)
