## 安装与升级

只需运行 HiProx-Setup.exe，退出旧版后选择本地可写目录。向导自动选择程序版本，首装时可以设置快捷方式、登录启动和安装后启动。升级沿用安装位置和设置。

- Windows 10 1607 及以上、Windows 11 x64 使用 .NET 8 标准版。默认目录为 %LocalAppData%\Programs\HiProx。
- Windows 7 SP1、8、8.1 和早期 Windows 10 x64 使用 .NET 6 兼容版。默认目录为 %LocalAppData%\Programs\HiProx7。兼容版检测到新版后可打开 GitHub 发布页，退出应用后运行同一个统一安装包进行升级。

向导和应用自带 .NET 及所需的应用本地 C 运行库。缺少可用的 WebView2 Runtime 时，向导调用内置的微软官方引导程序联网安装，再次检测成功后才继续。已有可用组件可离线安装。未包含 Windows 补丁、SP1 或完整离线 WebView2。旧系统需要能使用微软下载服务的网络、证书和系统更新。Windows 7/8/8.1 的 WebView2 最后版本为 109，已结束安全维护。旧系统安装和 TUN 尚待实机验证。

旧版迁移时，先在旧版关闭登录自启并退出。安装后，在尚未添加任何订阅时打开设置，选择“导入旧版配置”，选择旧版目录或其中的 data 文件夹。请使用原 Windows 账户。导入订阅、规则、节点收藏和偏好，不复制内核、代理恢复标记、备份或历史。原目录保留。

安装版个人数据保存在 %LocalAppData%\HiProx\data。Windows 卸载默认保留个人数据。在应用设置中选择卸载，可以另外勾选清除安装版数据并二次确认。

标准版更新渠道预设为 https://github.com/LeemonWorks/HiProx 的正式 GitHub Releases。默认手动检查，可开启启动时自动检查并下载。用户确认后退出，交由 Velopack 应用更新并重启。发布源未就绪时可直接使用新版安装包。不要将安装版当成 3.x 的单文件更新包。

