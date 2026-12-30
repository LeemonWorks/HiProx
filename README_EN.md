**HiProx is a free, open-source proxy client for Windows and macOS.** Compare routes before you connect. Once you’re in a call or working over SSH, the default policy won’t switch routes just because latency spikes.

Bring your own subscription or proxy. No HiProx account required.

**[Download for Windows x64](https://github.com/LeemonWorks/HiProx/releases/latest/download/HiProx-Setup.exe)** · [Website and documentation](https://leemonworks.github.io/HiProx/) · [Release notes and checksums](https://github.com/LeemonWorks/HiProx/releases/latest)

**HiProx is now available for Mac.** Import your existing subscriptions, compare routes, turn on the system proxy, and save your settings in an encrypted backup. Choose the installer for your Mac.

**macOS 5.1.3 Build 10** · Requires macOS 15 or later. Check the chip or processor in Apple menu → About This Mac, then download the matching DMG.

| Mac hardware | Installer | Checksum |
| --- | --- | --- |
| Apple Silicon | [Download ARM64 DMG](https://github.com/LeemonWorks/HiProx/releases/download/v5.1.3/HiProx-macOS-5.1.3-build10-arm64.dmg) | [ARM64 SHA-256](https://github.com/LeemonWorks/HiProx/releases/download/v5.1.3/HiProx-macOS-5.1.3-build10-arm64.dmg.sha256) |
| Intel processor | [Download x64 DMG](https://github.com/LeemonWorks/HiProx/releases/download/v5.1.3/HiProx-macOS-5.1.3-build10-x64.dmg) | [x64 SHA-256](https://github.com/LeemonWorks/HiProx/releases/download/v5.1.3/HiProx-macOS-5.1.3-build10-x64.dmg.sha256) |

Verify the SHA-256 checksum, then drag HiProx from the DMG to Applications. If macOS blocks the app on first launch, see the installation guide in the DMG.

[Simulate a route failure](https://leemonworks.github.io/HiProx/#stable) · [Try 99 sample routes](https://leemonworks.github.io/HiProx/#features) · [Read the full 5.1.3 release notes](https://github.com/LeemonWorks/HiProx/releases/tag/v5.1.3)

- **First macOS release · 5.1.3 Build 10.** Available for Apple Silicon and Intel, with HiProx Core 1.2.2. [Mac downloads](https://leemonworks.github.io/HiProx/#macos)
- **Windows 5.1.3.** Fixes Smart DNS checks with TUN enabled and keeps the verified encrypted resolvers after TUN is turned off. [Windows SHA-256 checksums](https://github.com/LeemonWorks/HiProx/releases/download/v5.1.3/SHA256SUMS)

[![Latest release](https://img.shields.io/github/v/release/LeemonWorks/HiProx)](https://github.com/LeemonWorks/HiProx/releases/latest)
[![Windows x64 installer downloads across releases](https://img.shields.io/github/downloads/LeemonWorks/HiProx/HiProx-Setup.exe?label=Windows%20x64%20downloads&displayAssetName=false)](https://github.com/LeemonWorks/HiProx/releases)
[![Apple Silicon Build 10 downloads](https://img.shields.io/github/downloads/LeemonWorks/HiProx/v5.1.3/HiProx-macOS-5.1.3-build10-arm64.dmg?label=Mac%20ARM64%20downloads&displayAssetName=false)](https://github.com/LeemonWorks/HiProx/releases/tag/v5.1.3)
[![Intel Mac Build 10 downloads](https://img.shields.io/github/downloads/LeemonWorks/HiProx/v5.1.3/HiProx-macOS-5.1.3-build10-x64.dmg?label=Mac%20Intel%20downloads&displayAssetName=false)](https://github.com/LeemonWorks/HiProx/releases/tag/v5.1.3)
[![GitHub Stars](https://img.shields.io/github/stars/LeemonWorks/HiProx)](https://github.com/LeemonWorks/HiProx/stargazers)
[![License: GPL-3.0-only](https://img.shields.io/badge/license-GPL--3.0--only-blue)](LICENSE)

[简体中文](README.md) · [Installation and updates](docs/installation.md) · [Configuration](docs/configuration.md) · [FAQ](docs/faq.md) · [Changelog](CHANGELOG.md) · [Discussions](https://github.com/LeemonWorks/HiProx/discussions)

## When will HiProx switch routes?

| What you want | What to choose |
| --- | --- |
| Keep a working route during a latency spike | **Stability first** is the default. After three consecutive confirmed failures, HiProx retests the current route. If it still fails, HiProx verifies a backup before switching. It won’t switch back just because the original route recovers. |
| Try another route and keep your policy | Choose **Switch**. Moving to a different route releases the previous pin. |
| Decide every switch yourself | Pin the route in its details or use manual mode. If it fails, you’ll need to switch yourself. |

A provider can rotate your exit IP on the same route. Switching routes can interrupt active connections.

## HiProx Core 1.2.3 · A successful probe, but the app is offline?

A cached DNS answer can make a broken resolver look healthy. HiProx Core builds on [Mihomo 1.19.33](https://github.com/MetaCubeX/mihomo/tree/v1.19.33) and adds an explicit check that bypasses the local cache. Everyday lookups still use it.

1. **DNS.** The client asks the proxy-hostname resolver about three public domains. At least two must pass.
2. **Route.** The client probes the active route through the core.
3. **Application.** When enabling TUN, HiProx sends an HTTPS request without an explicit proxy and checks that it goes through the virtual adapter. A failed check rolls back activation.

This tests the path to the check sites. Individual services can still restrict access. Standard users can toggle TUN after an administrator installs the service. Process-name rules require administrator mode.

[Resolver code](core/dns/resolver.go) · [TUN checks](engine/Modes.cs) · [Application request](TunService.cs)

**Other changes in the core**

- **Hysteria2** · Retries opening a QUIC stream once after an idle timeout, stateless reset or stream limit error. It never replays a write.
- **AnyTLS** · Adjusts the acknowledgement timeout based on recent response times. If a reused session fails to open a stream and the request is still active, it tries one fresh session.
- **Dual-stack networks** · Tunes IPv4 and IPv6 fallback timing and cancels redundant connection attempts once one succeeds.

[Core source](core/) · [Changes and build instructions](core/HIPROX.md)

## Which route should I use?

A low latency reading doesn’t guarantee a fast download. Select candidates across subscriptions, check their download budget, then compare the results with their last 30 days of local history. Sorting won’t switch your route.

Latency is the median of successful samples. Downloads use each selected route and consume its data. Weak networks and rate limits at the test server can affect results.

![HiProx routes with example data](docs/images/routes51.png)

| Goal | How to do it |
| --- | --- |
| Fit more routes on screen | Use compact rows, or switch to cards to compare protocols and measurements. |
| Compare subscriptions | Select the first N matches, change filters and add more. Check hidden selections and the traffic budget before starting. |
| Find a familiar route | Search by alias or original name and open details for up to 30 days of local test history. |
| Investigate a slow result | Check the confidence label. Try again later if the connection or test source is congested. |

[Test details and limitations](docs/release-5.1.2.md) · [Latency, transfer budgets and routing](docs/configuration.md)

## Everyday controls

- **Home.** Put route quality first, show or hide traffic, and pin websites. Browse six sites at a time by wheel, drag, arrows or dots.
- **Subscriptions.** Preview additions and removals. A suspicious automatic update can keep the previous cache. When a route is renamed, HiProx moves notes, favorites and exclusions only if the connection matches uniquely.
- **Troubleshooting.** Check the selected rule and route under Connections. Diagnostics offers connection repair. Start with `--safe-mode` to pause automatic connections.
- **Local storage.** Windows DPAPI protects core settings and active test history under the current account. [See what is stored and which services receive requests](PRIVACY.md).

| Task | How HiProx helps |
| --- | --- |
| Compare routes | Scan latency in parallel, or queue standard latency, full first response, and download tests for individual routes. Scheduled download tests are off by default; manual and automatic tests have separate download body budgets. |
| Update subscriptions | Detect subscription names and adapt the User-Agent automatically, set custom headers, or choose a direct or proxied fetch. Suspicious updates can be held for manual review while the cached subscription stays in use. |
| Manage DNS | Optional Smart DNS selects separate resolvers for domestic domains, the default group (such as foreign domains), and proxy hostnames. It is off by default and leaves Windows network adapter DNS settings alone. |
| Route traffic | Choose system proxy or TUN, then apply custom rules or use global mode. |
| Configure an app | Copy the local HTTP or SOCKS5 address. Both share one port, assigned automatically or fixed after a conflict check. |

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

If HiProx makes your day easier, please **⭐ star the project** or share the [repository](https://github.com/LeemonWorks/HiProx) with a friend. [Screenshots and sample posts](docs/promotion.md)

## 🚀 What's next

I'm focused on Windows for now, but I'd love to bring HiProx to more devices.

- 🪟 **Windows** — Ongoing updates and improvements
- 🤖 **Android** — First on my list to explore
- 🍎 **macOS** — Available for Apple Silicon and Intel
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

Powered by [HiProx Core 1.2.3](https://github.com/LeemonWorks/HiProx/blob/v5.1.3/core/HIPROX.md), a fork of [MetaCubeX/Mihomo](https://github.com/MetaCubeX/mihomo) ([v1.19.33](https://github.com/MetaCubeX/mihomo/releases/tag/v1.19.33)). IP Geolocation by [DB-IP](https://db-ip.com/), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).

## Support the author

You can optionally support the author on [Afdian](https://afdian.com/a/LeemonWorks) or [Mianbaoduo](https://mbd.pub/o/m/HiProx) at ¥5, ¥15, or ¥30. Support does not unlock features or provide proxy servers or subscriptions. Check the confirmation page for the amount and billing interval.
