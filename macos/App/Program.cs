using AppKit;
using ServiceManagement;
using CoreGraphics;
using Foundation;
using ObjCRuntime;
using WebKit;

namespace HiProx.PhaseOne;

internal static class Program
{
    private static void Main(string[] args)
    {
        if (args is ["--verify-update-image", var image])
        {
            var arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture ==
                System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64";
            var package = new DesktopSession.MacPackage(Version.Parse(DesktopSession.MacVersion), DesktopSession.MacBuild,
                $"HiProx-macOS-{DesktopSession.MacVersion}-build{DesktopSession.MacBuild}-{arch}.dmg", "", 0, "", null);
            try
            {
                if (!Path.IsPathFullyQualified(image) || !File.Exists(image) || Path.GetFileName(image) != package.Name)
                    throw new InvalidDataException("Expected an existing absolute update image path: " + image);
                Console.WriteLine("Checking update image " + image);
                var testFolder = Directory.CreateTempSubdirectory("HiProx-rollback-").FullName;
                Task.Run(() => MacDesktop.CheckUpdateAsync(image, package, testFolder)).GetAwaiter().GetResult();
                Console.WriteLine("PASS: updater verified mounted version, build, architecture, signature and rollback app copy.");
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                Environment.ExitCode = 1;
            }
            return;
        }
        var restore = args is ["--verify-packaged-restore", _];
        var fixture = args is ["--verify-packaged-flow" or "--verify-packaged-restore", var path] ? Path.GetFullPath(path) : null;
        var verifyInitialState = fixture is not null || args is ["--verify-initial-state"];

        NSApplication.Init();
        var application = NSApplication.SharedApplication;
        using var mutex = verifyInitialState ? null : new Mutex(false, "com.leemonworks.hiprox.macos.phase1");
        if (mutex != null)
        {
            try
            {
                if (!mutex.WaitOne(0))
                {
                    foreach (var app in NSWorkspace.SharedWorkspace.RunningApplications)
                        if (app.BundleIdentifier == NSBundle.MainBundle.BundleIdentifier && app.ProcessIdentifier != Environment.ProcessId)
                            app.Activate(NSApplicationActivationOptions.ActivateAllWindows);
                    return;
                }
            }
            catch (AbandonedMutexException) { }
        }
        application.ActivationPolicy = NSApplicationActivationPolicy.Regular;
        using var desktop = new MacDesktop(verifyInitialState, fixture, restore);
        if (verifyInitialState) _ = desktop.WatchInitialStateAsync();
        application.Delegate = desktop;
        try { application.Run(); }
        finally { mutex?.ReleaseMutex(); }
    }
}

internal sealed partial class MacDesktop(bool verifyInitialState, string? verificationFixture, bool verifyRestore) : NSApplicationDelegate
{
    private const string Bridge = """
        (() => {
          const channel = new EventTarget();
          window.chrome = window.chrome || {};
          window.chrome.webview = {
            postMessage(value) {
              if (value.op === 'backupConfig') { go('vault'); vaultOpen('vaultExport'); return; }
              window.webkit.messageHandlers.hiprox.postMessage(JSON.stringify(value));
            },
            addEventListener: (...arguments_) => channel.addEventListener(...arguments_),
            removeEventListener: (...arguments_) => channel.removeEventListener(...arguments_)
          };
          window.hiproxReceive = data => {
            if (data.kind === 'localPortReply') return window.localPortReply?.(data);
            if (data.kind === 'strategyReply') return window.strategyReply?.(data);
            channel.dispatchEvent(new MessageEvent('message', {data}));
          };
        })();
        """;
    private const string MacControls = """
        (() => {
          const hero = window.clayHero;
          window.clayHero = function(...args) {
            return hero(...args)
              .replace('添加来源', '导入订阅')
              .replace('支持订阅链接、本地 YAML 和单个节点。', '粘贴 HTTPS 订阅链接，或选择本地配置文件。')
              .replace('等待线路验证', '选一条线路')
              .replace('导入后会自动探测候选线路，可在线路页查看结果。', '在「线路」查看延迟，选择可用的主线路。')
              .replace('开启流量接管', '打开系统代理')
              .replace('线路就绪后，在首页手动开启系统代理，或按需开启 TUN。', '回到首页点电源按钮，按 macOS 提示确认即可。');
          };
          window.uninstallPrompt = () => panel('卸载 HiProx',
            '<p>先关闭 TUN 和系统代理。如果授权过网络服务，请在「诊断」撤销网络服务授权。</p>' +
            '<p>然后退出 HiProx，把「应用程序」中的 HiProx 移入废纸篓。本机配置与快照会保留。</p>',
            'macUninstall', btn('打开诊断',"hide();go('diagnostics')",'solid') + btn('取消','hide()','outline'));
          window.legacyPrompt = () => go('vault');
          const wrap = window.previewIntake;
          window.previewIntake = function(verge) {
            if (verge) {
              const picker = document.getElementById('intakeFiles');
              if (picker) { toast('请选择 Clash Verge 导出的本地配置文件'); picker.click(); }
              return;
            }
            return wrap.apply(this, arguments);
          };
          window.exitPanel = () => window.webkit.messageHandlers.hiprox.postMessage('{"op":"quit"}');
          window.tunDialog = () => {
            const enable = !d.tun;
            if (enable && d.tunVersionApproval) { send('tun',{enable:true}); return; }
            const message = enable
              ? 'macOS 会请求管理员授权，创建临时虚拟网卡并接管 IPv4 和 IPv6 路由。其他 VPN 可能发生冲突。关闭窗口后继续运行，退出时移除网卡。'
              : '关闭后，未使用系统代理的应用可能直接连接。';
            panel(enable ? '开启 TUN 虚拟网卡？' : '关闭 TUN 虚拟网卡？',
              '<p>' + message + '</p>' + btn(enable ? '授权并开启' : '确认关闭',
                "hide();send('tun',{enable:" + enable + "})", 'solid block') + btn('取消','hide()','outline block'));
          };
          window.openTunOnce = () => confirmPanel('仅授权开启这一次？',
            '<p>macOS 会请求管理员授权。退出 HiProx 或关闭 TUN 后，本次授权的网络接管结束。</p>',
            '授权并开启', ok => { if (ok) send('tun',{enable:true,perUse:true}); });
          window.manageTun = () => confirmPanel('撤销网络服务授权？',
            '<p>下次使用此网络服务时需要重新授权。</p>', '撤销授权',
            ok => { if (ok) send('tunServiceRemove'); });
          const originalAudit = window.auditSection;
          window.auditSection = () => originalAudit().replace(
            /<p>服务仅负责虚拟网卡转发。[\s\S]*?(?=<div class="between"><h2>连接异常)/,
            d.tunVersionApproval
              ? '<p>首次使用本版本时需要管理员授权。关闭 TUN 会释放虚拟网卡。</p>' +
                '<div class="between">' +
                btn('本次授权开启','openTunOnce()','outline',d.busy||d.tun||d.dead?'disabled':'') +
                btn('撤销网络服务授权','manageTun()','outline',d.busy||d.tun||d.system?'disabled':'') + '</div>'
              : '<p>Mac 网络服务随 TUN 按需启动，关闭后释放虚拟网卡。</p>');
          const originalVaultOpen = window.vaultOpen;
          window.vaultOpen = op => {
            originalVaultOpen(op);
            const legacy = document.getElementById('vaultLegacy');
            if (legacy) legacy.closest('label').hidden = true;
          };
          const originalVaultSubmit = window.vaultSubmit;
          let confirmedUpload = false;
          window.vaultSubmit = op => {
            confirmedUpload = op === 'vaultUpload' && document.getElementById('vaultOverwrite')?.checked === true;
            try { return originalVaultSubmit(op); }
            finally { confirmedUpload = false; }
          };
          const originalVaultSend = window.vaultSend;
          window.vaultSend = (op, args) => originalVaultSend(op,
            op === 'vaultUpload' ? {...args, overwrite:confirmedUpload} : args);
          const originalVault = window.vaultPage;
          window.vaultPage = () => originalVault().replaceAll('Windows 账户', 'Mac 用户').replace('密码备份可跨设备使用', '密码备份可与 Windows 5.1.2 互导');
          const originalSpeedBudgetPanel = window.speedBudgetPanel;
          window.speedBudgetPanel = () => {
            originalSpeedBudgetPanel();
            const details = [...document.querySelectorAll('#modal p')].find(p=>p.textContent.includes('自动模式按出口'));
            if (details) details.textContent = '手动测速可选下载源和正文预算。自动选源使用 Cloudflare，基准默认固定 OVHcloud。';
          };
          window.benchmarkTraffic = () => `快速仅测延迟，智能加测下载，深度和基准增加首次响应。单次或整队最多 ${d.speed?.budgetMiB??8} MiB 正文，协议开销另计。`;
        })();
        """;
    private NSWindow? window;
    private WKWebView? web;
    private WKUserContentController? scripts;
    private Navigation? navigation;
    private ScriptMessages? messages;
    private LocalFilePicker? filePicker;
    private NSStatusItem? status;
    private NSMenu? applicationMenu;
    private WindowClose? windowClose;
    private DesktopSession? session;
    private bool terminating;
    private bool shutdownComplete;
    private volatile bool startupVerified;

    internal async Task WatchInitialStateAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(60)).ConfigureAwait(false);
        if (startupVerified && verificationFixture is null)
        {
            await Task.Delay(TimeSpan.FromSeconds(120)).ConfigureAwait(false);
            Console.Error.WriteLine("FAIL: native file panel verification timed out after startup.");
        }
        else Console.Error.WriteLine("FAIL: packaged application verification exceeded 60 seconds.");
        Environment.Exit(1);
    }

    public override void DidFinishLaunching(NSNotification notification)
    {
        if (verifyInitialState) MacSystemProxy.VerifyFields();
        var resources = NSBundle.MainBundle.ResourcePath!;
        var icon = new NSImage(Path.Combine(resources, "HiProx.icns"));
        if (icon is null || !icon.IsValid) throw new IOException("无法加载 HiProx 图标");
        NSApplication.SharedApplication.ApplicationIconImage = icon;
        if (verifyInitialState) Console.WriteLine("PASS: AppKit loaded the HiProx application icon.");
        var view = NSUrl.FromFilename(Path.Combine(resources, "app.html"));
        IProfileStore? storage = verificationFixture is { } fixture
            ? new EncryptedProfileStore(fixture + ".profile", _ => File.ReadAllBytes(fixture + ".key"))
            : verifyInitialState ? null : MacProfile.Open();
        var coreExecutable = Path.GetFullPath(Path.Combine(resources, "..", "Helpers", "hiprox-core"));
        session = new DesktopSession(coreExecutable,
            verificationFixture is null ? null : new Uri("http://fixture.invalid/probe"),
            profileStore: storage,
            downloadFixture: verificationFixture is null ? null : new Uri("http://fixture.invalid/download"),
            systemProxy: verifyInitialState ? null : new MacSystemProxy(MacProfile.Open("proxy-session.bin"), coreExecutable))
        {
            TunDiagnosticPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Library", "Logs", "HiProx", "tun-last-attempt.jsonl"),
            WirelessNetwork = name => CoreWlan.CWWiFiClient.SharedWiFiClient.FromName(name)?.Ssid,
            SafeStart = !verifyInitialState && Arguments.Contains("--safe-mode"),
            ResumeProxy = !verifyInitialState && Arguments.Contains("--resume-proxy"),
            ResumeTun = !verifyInitialState && Arguments.Contains("--resume-tun"),
            UpdateArchitecture = NativeArchitecture(),
            PreviousUpdate = verifyInitialState ? null : UpdateResult(),
            RememberUpdate = package => NSUserDefaults.StandardUserDefaults.SetString($"{package.Version} Build {package.Build}", "PendingVersion"),
            PrepareUpdate = PrepareMacUpdateAsync,
            OpenOnExit = path => BeginInvokeOnMainThread(() => { pendingDmg = path; Quit(); }),
            CanRetryProfileKeychain = verifyInitialState ? null : () => MacProfile.CanRetry,
            RetryProfileKeychain = verifyInitialState ? null : MacProfile.Retry,
            QualityStore = verifyInitialState ? null : MacProfile.Open("monitor-quality.bin"),
            BudgetStore = verifyInitialState ? null : MacProfile.Open("speed-budget.bin"),
            VaultFiles = verifyInitialState ? null : new MacVaultFiles(),
            LowPowerMode = () => NSProcessInfo.ProcessInfo.LowPowerModeEnabled,
            LoginEnabled = verifyInitialState ? null : () => SMAppService.MainApp.Status == SMAppServiceStatus.Enabled,
            SetLoginEnabled = enabled =>
            {
                var service = SMAppService.MainApp;
                NSError? error;
                var changed = enabled ? service.Register(out error) : service.Unregister(out error);
                if (!changed) throw new IOException(error?.LocalizedDescription ?? "请检查系统登录项设置。");
            }
        };
        session.Message += Deliver;
        if (!verifyInitialState) session.DesktopNotice += NotifyUser;
        session.CopyRequested += CopyToPasteboard;

        scripts = new WKUserContentController();
        navigation = new Navigation(view.AbsoluteString);
        messages = new ScriptMessages(view.AbsoluteString, Receive);
        filePicker = new LocalFilePicker(view.AbsoluteString);
        scripts.AddScriptMessageHandler(messages, "hiprox");
        scripts.AddUserScript(new WKUserScript(new NSString(Bridge), WKUserScriptInjectionTime.AtDocumentStart, true));
        scripts.AddUserScript(new WKUserScript(new NSString(MacControls), WKUserScriptInjectionTime.AtDocumentEnd, true));
        var configuration = new WKWebViewConfiguration { UserContentController = scripts, WebsiteDataStore = WKWebsiteDataStore.NonPersistentDataStore };
        web = new WKWebView(new CGRect(0, 0, 1120, 760), configuration) { NavigationDelegate = navigation, UIDelegate = filePicker };
        window = new NSWindow(new CGRect(0, 0, 1120, 760),
            NSWindowStyle.Titled | NSWindowStyle.Closable | NSWindowStyle.Miniaturizable | NSWindowStyle.Resizable,
            NSBackingStore.Buffered, false)
        {
            Title = "HiProx",
            ContentView = web,
            MinSize = new CGSize(700, 510)
        };
        windowClose = new WindowClose(window, session);
        window.Delegate = windowClose;
        window.Center();
        AddMenus();
        if (!verifyInitialState)
        {
            wakeObserver = NSWorkspace.SharedWorkspace.NotificationCenter.AddObserver(
                NSWorkspace.DidWakeNotification, _ => ResumeNetwork());
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnAddressChanged;
        }
        web.LoadFileUrl(view, view);
        if (!verifyInitialState && Arguments.Contains("--tray")) session.SetWindowVisible(false);
        else Open();
    }

    private void AddMenus()
    {
        var main = new NSMenu();
        var entry = new NSMenuItem("HiProx");
        var appMenu = new NSMenu("HiProx");
        applicationMenu = appMenu;
        appMenu.AddItem(new NSMenuItem("打开 HiProx", "o", (_, _) => Open()));
        appMenu.AddItem(NSMenuItem.SeparatorItem);
        appMenu.AddItem(new NSMenuItem("退出 HiProx", "q", (_, _) => Quit()));
        entry.Submenu = appMenu;
        main.AddItem(entry);
        var edit = new NSMenuItem("编辑");
        var editMenu = new NSMenu("编辑");
        editMenu.AddItem(new NSMenuItem("撤销", new Selector("undo:"), "z"));
        editMenu.AddItem(NSMenuItem.SeparatorItem);
        editMenu.AddItem(new NSMenuItem("剪切", new Selector("cut:"), "x"));
        editMenu.AddItem(new NSMenuItem("复制", new Selector("copy:"), "c"));
        editMenu.AddItem(new NSMenuItem("粘贴", new Selector("paste:"), "v"));
        editMenu.AddItem(new NSMenuItem("全选", new Selector("selectAll:"), "a"));
        edit.Submenu = editMenu;
        main.AddItem(edit);
        var windows = new NSMenuItem("窗口");
        var windowMenu = new NSMenu("窗口");
        windowMenu.AddItem(new NSMenuItem("关闭窗口", "w", (_, _) => window?.PerformClose(this)));
        windows.Submenu = windowMenu;
        main.AddItem(windows);
        NSApplication.SharedApplication.MainMenu = main;

        status = NSStatusBar.SystemStatusBar.CreateStatusItem(NSStatusItemLength.Variable);
        if (status.Button is { } button)
        {
            var image = new NSImage(Path.Combine(NSBundle.MainBundle.ResourcePath!, "HiProx.icns"));
            if (image is not null)
            {
                image.Size = new CGSize(18, 18);
                button.Image = image;
                button.ToolTip = "HiProx";
            }
            else button.Title = "HiProx";
        }
        var statusMenu = new NSMenu("HiProx");
        statusMenu.AddItem(new NSMenuItem("打开 HiProx", (_, _) => Open()));
        statusMenu.AddItem(NSMenuItem.SeparatorItem);
        proxyMenu = new NSMenuItem("开启系统代理", (_, _) => SendMenu("power"));
        statusMenu.AddItem(proxyMenu);
        statusMenu.AddItem(new NSMenuItem("快速检测主线路", (_, _) => SendMenu("quickMain")));
        statusMenu.AddItem(new NSMenuItem("查看旧版与回退说明", (_, _) => ShowRollback()));
        routeMenu = new NSMenu("切换线路");
        statusMenu.AddItem(new NSMenuItem("切换线路") { Submenu = routeMenu });
        statusMenu.AddItem(NSMenuItem.SeparatorItem);
        statusMenu.AddItem(new NSMenuItem("退出 HiProx", (_, _) => Quit()));
        status.Menu = statusMenu;
    }

    private void Open()
    {
        if (terminating) return;
        session?.SetWindowVisible(true);
        window?.MakeKeyAndOrderFront(this);
        NSApplication.SharedApplication.Activate();
    }

    private void Quit() => NSApplication.SharedApplication.Terminate(this);

    private void CopyToPasteboard(string value)
    {
        BeginInvokeOnMainThread(() =>
        {
            if (terminating) return;
            var board = NSPasteboard.GeneralPasteboard;
            board.ClearContents();
            var copied = board.SetStringForType(value, NSPasteboardType.String.GetConstant()!.ToString());
            web?.EvaluateJavaScript(copied ? "toast('已复制到剪贴板')" : "toast('复制失败','warning')", (_, _) => { });
        });
    }

    private void Deliver(string json)
    {
        BeginInvokeOnMainThread(() =>
        {
            if (terminating || web is null) return;
            if (!verifyInitialState && json.Contains("\"generation\"", StringComparison.Ordinal))
                UpdateDesktopStatus(json);
            if (json.StartsWith("{\"kind\":\"menuStatus\"", StringComparison.Ordinal)) return;
            var script = $"window.hiproxReceive({json});";
            if (verifyInitialState && !startupVerified)
            {
                script += verifyRestore ? """
                    typeof d !== 'undefined' && !d.dead && Number.isInteger(d.port) && d.lines.length === 3 &&
                    d.sources.length === 1 && d.lines[0].favorite === true && !!document.getElementById('app')?.firstChild;
                    """ : """
                    typeof d !== 'undefined' && d.generation === 1 && d.dead === true &&
                    Array.isArray(d.lines) && d.lines.length === 0 &&
                    !!document.querySelector("#app button[onclick*='addSource()']");
                    """;
                web.EvaluateJavaScript(script, (result, error) =>
                {
                    if (error is null && result is NSNumber { BoolValue: true })
                    {
                        startupVerified = true;
                        if (verifyRestore)
                        {
                            Console.WriteLine("PASS: packaged app restarted with three persisted lines and the saved favorite.");
                            _ = VerifyRestoredCoreAsync();
                            return;
                        }
                        Console.WriteLine("PASS: packaged AppKit/WKWebView ready, initial state received and empty home rendered.");
                        if (verificationFixture is null)
                        {
                            try
                            {
                                if (!NSThread.IsMain) throw new InvalidOperationException("WebKit callback is not on the AppKit thread");
                                Console.WriteLine("Checking backup controls on the AppKit thread.");
                                MacVaultFiles.VerifyPanels();
                                Environment.Exit(0);
                            }
                            catch (Exception failure)
                            {
                                Console.Error.WriteLine("FAIL: native panels: " + failure);
                                Environment.Exit(1);
                            }
                        }
                        else _ = VerifyPackagedFlowAsync(verificationFixture);
                        return;
                    }
                    Console.Error.WriteLine($"FAIL: packaged initial state did not render. {error?.LocalizedDescription}");
                    Environment.Exit(1);
                });
                return;
            }
            web.EvaluateJavaScript(script, (_, _) => { });
        });
    }

    private async void Receive(string json)
    {
        if (terminating || session is null) return;
        try
        {
            if (json == """{"op":"quit"}""") Quit();
            else if (!verifyInitialState && HandleHostCommand(json)) return;
            else await session.HandleAsync(json);
        }
        catch (Exception error) when (verifyInitialState)
        {
            Console.Error.WriteLine(error);
            Environment.Exit(1);
        }
        catch (Exception error) when (error is System.Text.Json.JsonException or IOException or System.ComponentModel.Win32Exception)
        {
            web?.EvaluateJavaScript("if (typeof toast === 'function') toast('操作失败，请检查 HiProx Core 文件。','warning')", (_, _) => { });
        }
    }

    public override bool ApplicationShouldTerminateAfterLastWindowClosed(NSApplication sender) => false;

    public override bool ApplicationShouldHandleReopen(NSApplication sender, bool hasVisibleWindows)
    {
        Open();
        return true;
    }

    public override NSApplicationTerminateReply ApplicationShouldTerminate(NSApplication sender)
    {
        if (shutdownComplete || session is null) return NSApplicationTerminateReply.Now;
        if (!terminating)
        {
            terminating = true;
            _ = FinishShutdownAsync(sender, session);
        }
        return NSApplicationTerminateReply.Later;
    }

    private async Task FinishShutdownAsync(NSApplication application, DesktopSession desktop)
    {
        try
        {
            await desktop.DisposeAsync();
            BeginInvokeOnMainThread(() =>
            {
                scripts?.RemoveScriptMessageHandler("hiprox");
                desktop.Message -= Deliver;
                desktop.DesktopNotice -= NotifyUser;
                desktop.CopyRequested -= CopyToPasteboard;
                if (wakeObserver is not null)
                {
                    NSWorkspace.SharedWorkspace.NotificationCenter.RemoveObserver(wakeObserver);
                    System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnAddressChanged;
                }
                resumeDelay?.Cancel();
                mini?.OrderOut(this);
                shutdownComplete = true;
                if (pendingDmg != null && !NSWorkspace.SharedWorkspace.OpenUrl(NSUrl.FromFilename(pendingDmg)))
                {
                    using var alert = new NSAlert { MessageText = "请手动打开更新包", InformativeText = pendingDmg };
                    alert.RunModal();
                }
                application.ReplyToApplicationShouldTerminate(true);
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            BeginInvokeOnMainThread(() =>
            {
                if (pendingDmg != null) NSUserDefaults.StandardUserDefaults.RemoveObject("PendingVersion");
                pendingDmg = null;
                terminating = false;
                application.ReplyToApplicationShouldTerminate(false);
                using var alert = new NSAlert { MessageText = "HiProx 未能完成退出清理", InformativeText = "应用仍在运行。请检查网络设置和系统授权，再次尝试退出。" };
                alert.RunModal();
            });
        }
    }

    private sealed class WindowClose(NSWindow owner, DesktopSession desktop) : NSWindowDelegate
    {
        public override bool WindowShouldClose(NSObject sender)
        {
            desktop.SetWindowVisible(false);
            owner.OrderOut(sender);
            return false;
        }
    }

    private sealed class Navigation(string? trustedUrl) : WKNavigationDelegate
    {
        public override void DecidePolicy(WKWebView webView, WKNavigationAction action, Action<WKNavigationActionPolicy> decisionHandler)
        {
            var allowed = action.TargetFrame?.MainFrame == true && action.Request.Url?.AbsoluteString == trustedUrl;
            decisionHandler(allowed ? WKNavigationActionPolicy.Allow : WKNavigationActionPolicy.Cancel);
        }
    }

    private sealed class ScriptMessages(string? trustedUrl, Action<string> receive) : WKScriptMessageHandler
    {
        public override void DidReceiveScriptMessage(WKUserContentController controller, WKScriptMessage message)
        {
            if (message.FrameInfo.MainFrame && message.FrameInfo.Request.Url?.AbsoluteString == trustedUrl
                && message.Body is NSString text && text.Length <= 8_200_000)
                receive(text.ToString());
        }
    }

    private sealed class LocalFilePicker(string? trustedUrl) : WKUIDelegate
    {
        public override void RunOpenPanel(WKWebView view, WKOpenPanelParameters parameters, WKFrameInfo frame,
            Action<NSUrl[]> complete)
        {
            if (!frame.MainFrame || frame.Request.Url?.AbsoluteString != trustedUrl)
            {
                complete(null!);
                return;
            }
            using var dialog = NSOpenPanel.OpenPanel;
            if (dialog is null)
            {
                try
                {
                    var path = MacVaultFiles.ChoosePath("选择本地配置");
                    complete(path is null ? null! : [NSUrl.FromFilename(path)]);
                }
                catch (IOException error)
                {
                    using var alert = new NSAlert { MessageText = error.Message };
                    alert.RunModal();
                    complete(null!);
                }
                return;
            }
            dialog.CanChooseFiles = true;
            dialog.CanChooseDirectories = false;
            dialog.AllowsMultipleSelection = parameters.AllowsMultipleSelection;
            complete(dialog.RunModal() == (nint)NSModalResponse.OK ? dialog.Urls : null!);
        }
    }
}
