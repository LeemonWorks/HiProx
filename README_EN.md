![HiProx 5.1](docs/images/hiprox51-en.svg)

[![Latest release](https://img.shields.io/github/v/release/LeemonWorks/HiProx)](https://github.com/LeemonWorks/HiProx/releases/latest)
[![Installer downloads (all releases, HiProx-Setup.exe only)](https://img.shields.io/github/downloads/LeemonWorks/HiProx/HiProx-Setup.exe?label=installer%20downloads)](https://github.com/LeemonWorks/HiProx/releases)
[![GitHub Stars](https://img.shields.io/github/stars/LeemonWorks/HiProx)](https://github.com/LeemonWorks/HiProx/stargazers)
[![License: GPL-3.0-only](https://img.shields.io/badge/license-GPL--3.0--only-blue)](LICENSE)

**[Download for Windows x64](https://github.com/LeemonWorks/HiProx/releases/latest/download/HiProx-Setup.exe)** · [Website and documentation](https://leemonworks.github.io/HiProx/) · [Release notes and checksums](https://github.com/LeemonWorks/HiProx/releases/latest)

**[5.1.2 · Seven highlights](docs/release-5.1.2.md)** · **HiProx Core 1.2.2** can recheck DNS without a cached answer. When you turn TUN on, HiProx also verifies that an application can reach the web through the virtual adapter. If that check fails, it rolls back.

- **Standard-user TUN.** Approve the network service on first use. Process-name rules still require administrator mode.
- **Route control and testing.** Switch without pinning. Pause a batch on a confirmed shared failure and retry unfinished routes after repair.
- **Customizable Home.** See route quality first. Pin and reorder websites, six per page, and navigate by wheel, drag, arrows or dots.

If HiProx makes your day easier, please **⭐ star the project** or share the [repository](https://github.com/LeemonWorks/HiProx) with a friend. [Screenshots and sample posts](docs/promotion.md)

[简体中文](README.md) · [Installation and updates](docs/installation.md) · [Configuration](docs/configuration.md) · [FAQ](docs/faq.md) · [Changelog](CHANGELOG.md) · [Discussions](https://github.com/LeemonWorks/HiProx/discussions)

HiProx is an open-source proxy manager for Windows x64. **The default stability-first mode stays on your route through latency spikes.** After three consecutive confirmed failures, HiProx retests the current route and verifies a backup if it still fails. After failover, it doesn’t switch back just because the old route recovers. Bring your own subscription or proxy configuration.

## Compare routes before switching

For a call, look at latency. For large downloads, compare throughput. Sort by either column without changing your active route. Download tests use traffic on the route being tested, so start with a shortlist.

![HiProx routes with example data](docs/images/routes51.png)

| Goal | Try this in 5.1 |
| --- | --- |
| Fit more routes on screen | Use compact rows, or switch to cards to compare protocols and measurements. |
| Compare subscriptions | Select the first N matches, change filters and add more. Check hidden selections and the traffic budget before starting. |
| Find a familiar route | Search by alias or original name and open details for up to 30 days of local test history. |
| Investigate a slow result | Check the confidence label. Try again later if the connection or test source is congested. |

## What you can do

| Task | How HiProx helps |
| --- | --- |
| Stay on a route | Choose automatic failover or switch manually. The provider may still rotate your exit IP. |
| Compare routes | Scan latency in parallel, or queue standard latency, full first response, and download tests for individual routes. Scheduled download tests are off by default; manual and automatic tests have separate download body budgets. |
| Update subscriptions | Detect subscription names and adapt the User-Agent automatically, set custom headers, or choose a direct or proxied fetch. Suspicious updates can be held for manual review while the cached subscription stays in use. |
| Manage DNS | Optional Smart DNS selects separate resolvers for domestic domains, the default group (such as foreign domains), and proxy hostnames. It is off by default and leaves Windows network adapter DNS settings alone. |
| Route traffic | Choose system proxy or TUN, then apply custom rules or use global mode. |
| Configure an app | Copy the local HTTP or SOCKS5 address. Both share one port, assigned automatically or fixed after a conflict check. |
| Diagnose a connection | Inspect the route each connection took, check your exit IP and run UDP diagnostics. |

## ⚡ HiProx Core 1.2.2

HiProx Core builds on [Mihomo](https://github.com/MetaCubeX/mihomo). We focus on opening new connections when network conditions fluctuate while keeping existing streams running.

- **1.2.2** · Explicit resolver checks can request fresh DNS answers. The client checks three public domains to help detect failures that a cached answer could hide.
- **1.2.1** · Verifies the direct, default, and proxy-hostname resolvers separately and fixes a race between closing an AnyTLS stream and reusing its session.
- **Hysteria2** · Retries opening a QUIC stream once after an idle timeout, stateless reset or stream limit error. It never replays a write.
- **AnyTLS** · Adjusts the acknowledgement timeout based on recent response times. If a reused session fails to open a stream and the request is still active, it tries one fresh session.
- **Dual-stack networks** · Tunes IPv4 and IPv6 fallback timing and cancels redundant connection attempts once one succeeds.

[Core source](core/) · [Changes and build instructions](core/HIPROX.md)

## Getting started

1. Quit any other client managing the system proxy or TUN. Run `HiProx-Setup.exe` and choose a writable folder. Internet access is required if WebView2 needs to be installed.
2. Under **Subs**, add a trusted subscription or share link, or import a profile. Review the imported entries and select your main route.
3. Under **Settings → Proxy**, copy the HTTP or SOCKS5 address for apps you want to configure individually. Enable the system proxy for apps that follow it.
4. Use **Routes** to check latency. Open a route’s details to run a separate download test and see up to 30 days of local on-demand and scheduled test history. Use **Conns** to see where traffic went. When finished, use the tray option to exit and restore the proxy settings.

Legacy Windows installation and TUN still need testing on physical machines. See the [installation guide](docs/installation.md) for compatibility details.

## Inside HiProx

Windows 11 VM screenshots with simulated routes and readings. Select an image to enlarge.

<details>
<summary>From dashboard to batch tests</summary>

![From dashboard to batch tests](docs/images/tour51.gif)

</details>

| Dashboard | Dark mode |
| --- | --- |
| ![Dashboard](docs/images/home51.png) | ![Dark](docs/images/dark51.png) |
| ![Cards](docs/images/cards51.png) | ![Multi-select](docs/images/select51.png) |

## 🚀 What's next

I'm focused on Windows for now, but I'd love to bring HiProx to more devices.

- 🪟 **Windows** — Ongoing updates and improvements
- 🤖 **Android** — First on my list to explore
- 🍎 **macOS** — Assessing feasibility
- 🐧 **Linux** — Assessing feasibility
- 📱 **iOS** — Something to explore down the road

I'm building HiProx solo, and I have more ideas than hours in the day. I haven't set release dates for other platforms yet.

Want HiProx on another device? Give the project a **⭐ Star**, share it with a friend, or tell me in [Ideas](https://github.com/LeemonWorks/HiProx/discussions/categories/ideas) which platform you'd like to see next and how you'd use it.

**Every Star, every bit of feedback, and every show of support keeps me going. ❤️**

> When's the Android version coming? Maybe your Star is the one that'll get me started. 👀

## 💬 Feedback and suggestions

HiProx is still growing, and I'm sure there are things I've overlooked or could do better.

If you have a question about using HiProx, feel free to ask in [Q&A](https://github.com/LeemonWorks/HiProx/discussions/categories/q-a). If you find a feature awkward to use or have an idea you'd love to see in HiProx, I'd love to hear about it in [Ideas](https://github.com/LeemonWorks/HiProx/discussions/categories/ideas). If you run into a bug you can reproduce, please report it in [GitHub Issues](https://github.com/LeemonWorks/HiProx/issues).

I'll read every comment with an open mind and do my best to act on your feedback as time and my skills allow.

**I can only think of so much on my own. I'm looking forward to making HiProx better together. ❤️**

> Don't hold back! Your little suggestion might just become a feature in the next release. 👀

## Build and contribute

[Core, database and installer build](docs/SOURCES.md) · [Build input checksums](INPUTS.sha256) · [Contributing](CONTRIBUTING.md) · [Security reporting](SECURITY.md) · [Privacy](PRIVACY.md)

Copyright © 2026 LeemonWorks. HiProx’s own code is licensed under [GPL-3.0-only](LICENSE). When distributing a modified version, follow the GPL requirements for licensing, modification notices, and corresponding source. Third-party components retain their own licenses. See [third-party notices](THIRD_PARTY_NOTICES.md) and [trademarks](TRADEMARK.md).

Powered by [HiProx Core 1.2.2](core/HIPROX.md), a fork of [MetaCubeX/Mihomo](https://github.com/MetaCubeX/mihomo) ([v1.19.33](https://github.com/MetaCubeX/mihomo/releases/tag/v1.19.33)). IP Geolocation by [DB-IP](https://db-ip.com/), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).

## Support the author

You can optionally support the author on [Afdian](https://afdian.com/a/LeemonWorks) or [Mianbaoduo](https://mbd.pub/o/m/HiProx) at ¥5, ¥15, or ¥30. Support does not unlock features or provide proxy servers or subscriptions. Check the confirmation page for the amount and billing interval.
