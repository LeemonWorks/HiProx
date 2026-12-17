# HiProx · 分享素材 / Media kit

[宣传图 / Cover](images/hero.jpg) · [首页 / Dashboard](images/dashboard.png) · [线路 / Routes](images/lines.png) · [端口 / Port](images/port.png)

截图使用示例数据。Screenshots show example data.

**4.5.0 转发短句** · 想固定一条线路，又想知道出口 IP 为什么变了？HiProx 支持固定线路、并发测延迟和出口变化记录。免费开源，Windows x64 可用，需自备线路。欢迎分享 https://github.com/LeemonWorks/HiProx

**Share 4.5.0** · Pin a route, compare latency across proxies and see when your exit IP changes. HiProx is free and open source for Windows x64. Bring your own proxies. https://github.com/LeemonWorks/HiProx

## 中文短帖

开着会，线路因为延迟抖了一下就自动切走？我做了 HiProx，一款开源的 Windows 代理管理工具。默认连续三次探测失败，且备用线路验证通过，才会自动切换。也可以完全手动。支持并发测延迟、按需测下载速度，需自备订阅或线路。

https://github.com/LeemonWorks/HiProx

## 中文社区介绍

**我做了 HiProx，让 Windows 上的代理线路少一点来回切换**

选线路时，我想快速找出延迟低的几条。选好之后，我更希望它能保持连接，别因为另一条线路突然快了几十毫秒就切过去。

HiProx 把这两件事分开了。在线路页可以并发测延迟，再对候选线路单独测下载速度。连接后，默认策略会等到连续三次探测失败，再检查备用线路。备用线路通过验证才切换。想自己决定何时切换，也可以选手动模式。

如果你经常给开发工具配置代理，可以固定本机端口，直接复制 HTTP 或 SOCKS5 地址。遇到分流问题，可以查看每条连接的实际去向和出口 IP。同一线路的服务商仍可能轮换 IP。

HiProx 基于 Mihomo，面向 Windows x64，自有代码采用 GPL-3.0-only。请自备订阅或线路。欢迎在 [GitHub Issues](https://github.com/LeemonWorks/HiProx/issues) 分享你希望自动切换的场景。

[项目主页](https://github.com/LeemonWorks/HiProx) · [安装包与校验文件](https://github.com/LeemonWorks/HiProx/releases/latest)

## English short post

A latency spike shouldn’t switch your proxy mid-call. HiProx for Windows checks a backup after three failed probes by default and switches only if it passes. Open source, powered by Mihomo. Bring your own proxy config.

https://github.com/LeemonWorks/HiProx

## English community post

**I built HiProx to keep Windows proxy routes steady through latency spikes**

When choosing a route, I want to compare several at once. Once I’m connected, I’d like to stay on that route even if another one gets a little faster.

HiProx checks latency in parallel and lets you run a separate download test on any promising route. By default, it waits for three consecutive failed probes, checks a backup, and switches only if the backup passes. You can also switch manually. Your provider may still rotate the exit IP on the same route.

For developer tools, you can pin a local port and copy the HTTP or SOCKS5 address. If a routing rule behaves unexpectedly, inspect the route each connection took and check the exit IP.

HiProx runs on Windows x64, uses Mihomo, and ships its own code under GPL-3.0-only. Bring your own subscription or proxy configuration. What would make you want to switch routes automatically? Feedback is welcome on [GitHub Issues](https://github.com/LeemonWorks/HiProx/issues).

[Project](https://github.com/LeemonWorks/HiProx) · [Installer and checksums](https://github.com/LeemonWorks/HiProx/releases/latest)
