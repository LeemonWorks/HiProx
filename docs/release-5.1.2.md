# HiProx 5.1.2 · HiProx Core 1.2.2 与七项重点更新

**Windows x64** · [下载安装包](https://github.com/LeemonWorks/HiProx/releases/download/v5.1.2/HiProx-Setup.exe) · [校验文件](https://github.com/LeemonWorks/HiProx/releases/download/v5.1.2/SHA256SUMS) · [内核改动](https://github.com/LeemonWorks/HiProx/blob/v5.1.2/core/HIPROX.md)

这次集中解决一个容易误判的问题。节点测速成功时，浏览器仍可能无法联网。5.1.2 将内核解析、线路可用性和应用实际访问分开验证。

1. **内核升级至 HiProx Core 1.2.2。** 基于 Mihomo 1.19.33。新增绕过本地缓存的实时 DNS 查询，客户端用三个公开域名复核节点解析器。日常访问仍使用缓存。
2. **普通权限开关 TUN。** 首次启用需授权安装 Windows 网络服务。以后可直接在首页开关。服务负责虚拟网卡转发，订阅和路由配置留在用户进程。升级后另一位管理员也能读取安装服务所需的程序文件。
3. **TUN 连通性检查与回滚。** 内置公共 DNS 在 TUN 下使用加密解析。启用后检查主线，并发送不指定代理的 HTTPS 请求，确认路由经过虚拟网卡。验证失败时撤销切换。关闭 TUN 重新加载普通 DNS。
4. **测速与修复。** 大批线路无响应时复核公共网络故障，确认异常后暂停队列，保留已完成结果。修复结果并发写入问题。诊断页可以修复连接、管理服务，启动异常时可用 `--safe-mode` 暂停自动连接。
5. **切换与固定分开。** 切到另一条线路时解除原固定，沿用当前策略。需要锁定时在详情里选择固定主线。手动模式仍需自行换线。
6. **首页优先展示线路质量。** 在右上角「调整首页」勾选或排列组件。实时流量按选择显示。
7. **常用网站横排分页。** 每组 6 个，最后一组不重复。支持滚轮、拖动、箭头和分页点。可置顶、排序，刷新结果保留当前页。

**源码构建**　v5.1.2 标签保留了最初的校验清单。使用下方 HiProx-5.1.2-source.zip 构建，其中已修正为 MetaCubeX 工具链生成的内核及服务哈希，程序源码与标签相同。

**升级提示**　从 5.1.1 运行安装包可保留设置，升级会短暂断开连接。建议先关闭 TUN，静默安装前退出客户端。服务更新可能再次请求授权。按进程名分流需使用管理员模式。安装包未签名，请核对本页校验文件。

**验证范围**　已在 Windows 11 虚拟机验证安装升级、普通账户开关 TUN 和网站交互。开发版曾对两个订阅共 98 条线路做回归，TUN 测速队列全部完成，89 条取得主测速延迟。该结果仅代表当次网络环境。线路由用户自行提供。

## English · HiProx Core 1.2.2 and seven highlights

1. **Core 1.2.2**, based on Mihomo 1.19.33, can bypass the local DNS cache for explicit checks. The client tests the proxy-hostname resolver against three public domains. Normal lookups remain cached.
2. **TUN for standard users.** Authorize service installation once and toggle TUN from Home. The service handles adapter forwarding while subscriptions and routing stay in the user process.
3. **End-to-end checks.** TUN uses encrypted equivalents for built-in public DNS servers. The client checks the active route and sends an HTTPS request through the adapter without an explicit proxy. Failed activation rolls back. Turning TUN off reloads normal DNS settings.
4. **Speed tests and recovery.** Large batches can pause on a confirmed shared network failure. Concurrent results are preserved. Diagnostics includes connection repair and service controls. Launch with `--safe-mode` to pause automatic connections.
5. **Switch without pinning.** Changing routes keeps the selected strategy. Pin a route explicitly in its details. Manual mode still requires manual switching.
6. **Home layout.** Route quality is visible by default. Choose and reorder widgets, including live traffic, from the top right.
7. **Website checks.** Browse six sites per page by wheel, drag, arrows or dots. Pin and reorder favorites. Refreshing results keeps your page.

For a source build, use the attached HiProx-5.1.2-source.zip. It corrects the original tag’s input checksums for the pinned MetaCubeX toolchain. The application and core sources are unchanged.

Run the installer to upgrade from 5.1.1 and keep your settings. Expect a brief interruption. Turn TUN off before upgrading and exit the app before silent installation. Service updates may request authorization again. Process-name rules require administrator mode. Verify the unsigned installer against SHA256SUMS.

Tested on a Windows 11 VM. A development build completed a 98-route TUN batch across two subscriptions, with 89 primary latency readings. Results vary by network. Bring your own routes.
