using AppKit;
using CoreGraphics;
using Foundation;
using ObjCRuntime;
using WebKit;

namespace HiProx.PhaseOne;

internal static class Program
{
    private static void Main(string[] args)
    {
        var restore = args is ["--verify-packaged-restore", _];
        var fixture = args is ["--verify-packaged-flow" or "--verify-packaged-restore", var path] ? Path.GetFullPath(path) : null;
        var verifyInitialState = fixture is not null || args is ["--verify-initial-state"];
        if (verifyInitialState) _ = MacDesktop.WatchInitialStateAsync();
        NSApplication.Init();
        var application = NSApplication.SharedApplication;
        application.ActivationPolicy = NSApplicationActivationPolicy.Regular;
        using var desktop = new MacDesktop(verifyInitialState, fixture, restore);
        application.Delegate = desktop;
        application.Run();
    }
}

internal sealed partial class MacDesktop(bool verifyInitialState, string? verificationFixture, bool verifyRestore) : NSApplicationDelegate
{
    private const string Bridge = """
        (() => {
          const channel = new EventTarget();
          window.chrome = window.chrome || {};
          window.chrome.webview = {
            postMessage(value) { window.webkit.messageHandlers.hiprox.postMessage(JSON.stringify(value)); },
            addEventListener: (...arguments_) => channel.addEventListener(...arguments_),
            removeEventListener: (...arguments_) => channel.removeEventListener(...arguments_)
          };
          window.hiproxReceive = data => channel.dispatchEvent(new MessageEvent('message', {data}));
        })();
        """;
    private const string MacControls = """
        (() => {
          const badge = document.createElement('p');
          badge.textContent = 'Mac 开发版 · 订阅、测速、本机代理';
          badge.setAttribute('role','status');
          badge.style.cssText = 'padding:6px 10px;margin:0;font-size:12px;color:inherit';
          document.querySelector('main').before(badge);
          const wrap = window.previewIntake;
          window.previewIntake = function(verge) {
            if (verge) return toast('Mac 开发版尚未接入旧客户端数据');
            return wrap.apply(this, arguments);
          };
          window.exitPanel = () => window.webkit.messageHandlers.hiprox.postMessage('{"op":"quit"}');
          window.runIce = () => toast('Mac 开发版尚未接入 UDP 对照检测');
          const originalSubs = window.subs;
          window.subs = () => originalSubs().replace('由当前 Windows 账户加密保存', '使用此 Mac 的钥匙串密钥加密保存');
          const originalSpeedBudgetPanel = window.speedBudgetPanel;
          window.speedBudgetPanel = () => {
            originalSpeedBudgetPanel();
            document.querySelectorAll('#speedAutoBudget,#speedAutoCandidates').forEach(input => input.disabled = true);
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
    private bool startupVerified;

    internal static async Task WatchInitialStateAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(60)).ConfigureAwait(false);
        Console.Error.WriteLine("FAIL: packaged application verification exceeded 60 seconds.");
        Environment.Exit(1);
    }

    public override void DidFinishLaunching(NSNotification notification)
    {
        var resources = NSBundle.MainBundle.ResourcePath!;
        var view = NSUrl.FromFilename(Path.Combine(resources, "app.html"));
        IProfileStore? storage = verificationFixture is { } fixture
            ? new EncryptedProfileStore(fixture + ".profile", _ => File.ReadAllBytes(fixture + ".key"))
            : verifyInitialState ? null : MacProfile.Open();
        session = new DesktopSession(Path.GetFullPath(Path.Combine(resources, "..", "Helpers", "hiprox-core")),
            verificationFixture is null ? null : new Uri("http://fixture.invalid/probe"),
            profileStore: storage,
            downloadFixture: verificationFixture is null ? null : new Uri("http://fixture.invalid/download"));
        session.Message += Deliver;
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
            Title = "HiProx Mac 开发版",
            ContentView = web,
            MinSize = new CGSize(700, 510)
        };
        windowClose = new WindowClose(window);
        window.Delegate = windowClose;
        window.Center();
        AddMenus();
        web.LoadFileUrl(view, view);
        Open();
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
        if (status.Button is { } button) button.Title = "HiProx";
        var statusMenu = new NSMenu("HiProx");
        statusMenu.AddItem(new NSMenuItem("打开 HiProx", (_, _) => Open()));
        statusMenu.AddItem(NSMenuItem.SeparatorItem);
        statusMenu.AddItem(new NSMenuItem("退出 HiProx", (_, _) => Quit()));
        status.Menu = statusMenu;
    }

    private void Open()
    {
        if (terminating) return;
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
            web?.EvaluateJavaScript(copied ? "toast('已复制订阅链接')" : "toast('复制失败','warning')", (_, _) => { });
        });
    }

    private void Deliver(string json)
    {
        BeginInvokeOnMainThread(() =>
        {
            if (terminating || web is null) return;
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
                        if (verificationFixture is null) Environment.Exit(0);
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
            else await session.HandleAsync(json);
        }
        catch (Exception error) when (verifyInitialState)
        {
            Console.Error.WriteLine(error);
            Environment.Exit(1);
        }
        catch (Exception error) when (error is System.Text.Json.JsonException or IOException or System.ComponentModel.Win32Exception)
        {
            web?.EvaluateJavaScript("if (typeof toast === 'function') toast('操作失败，请检查开发版 Core 文件。','warning')", (_, _) => { });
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
                desktop.CopyRequested -= CopyToPasteboard;
                shutdownComplete = true;
                application.ReplyToApplicationShouldTerminate(true);
            });
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception)
        {
            BeginInvokeOnMainThread(() =>
            {
                terminating = false;
                application.ReplyToApplicationShouldTerminate(false);
                using var alert = new NSAlert { MessageText = "HiProx 未能清理 Core 进程", InformativeText = "应用仍在运行，请再次退出。" };
                alert.RunModal();
            });
        }
    }

    private sealed class WindowClose(NSWindow owner) : NSWindowDelegate
    {
        public override bool WindowShouldClose(NSObject sender)
        {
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
            dialog.CanChooseFiles = true;
            dialog.CanChooseDirectories = false;
            dialog.AllowsMultipleSelection = parameters.AllowsMultipleSelection;
            complete(dialog.RunModal() == (nint)NSModalResponse.OK ? dialog.Urls : null!);
        }
    }
}
