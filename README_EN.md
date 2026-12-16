# HiProx

[简体中文](README.md) · Windows x64 · [GPL-3.0-only](LICENSE)

HiProx manages user-supplied proxy profiles, rules and connection diagnostics on Windows. The default policy keeps the selected route through latency spikes and verifies a fallback after repeated failures.

![Dashboard with synthetic data](docs/images/dashboard.png)

Exit any other client managing the system proxy or TUN. Run HiProx-Setup.exe, choose a writable directory and import a trusted profile. Missing WebView2 requires internet access. Use Settings → Proxy to copy the HTTP or SOCKS5 address. Both protocols share a loopback port. Choose automatic allocation or a fixed port from 1024 to 65535. Saving a change may interrupt connections.

[Download for Windows x64](https://github.com/LeemonWorks/HiProx/releases/latest/download/HiProx-Setup.exe). Legacy Windows support has not been tested on every target OS. See [installation](docs/installation.md), [configuration](docs/configuration.md), [build inputs](docs/SOURCES.md), [privacy](PRIVACY.md), [security](SECURITY.md) and [contributing](CONTRIBUTING.md).

Copyright © 2026 LeemonWorks. See [third-party notices](THIRD_PARTY_NOTICES.md) and [trademarks](TRADEMARK.md). Powered by [Mihomo](https://github.com/MetaCubeX/mihomo). IP Geolocation by [DB-IP](https://db-ip.com/), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).

[Voluntary support](https://afdian.com/a/LeemonWorks) does not unlock features or provide proxy services.
