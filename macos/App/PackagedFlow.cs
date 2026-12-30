using AppKit;
using Foundation;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

internal sealed partial class MacDesktop
{
    // This driver uses the packaged page's controls and the same AppKit menu actions as normal use.
    private async Task VerifyPackagedFlowAsync(string fixture)
    {
        try
        {
            await OnMainThreadAsync(() =>
            {
                if (window?.Title != "HiProx")
                    throw new InvalidOperationException("Unexpected macOS window title.");
                return true;
            });
            await ExecuteUiAsync("uninstallPrompt()");
            await WaitForUiAsync(
                "document.querySelector('#modal').innerText.includes('撤销网络服务授权') && " +
                "[...document.querySelectorAll('#modal button')].some(button => button.innerText === '打开诊断')",
                "macOS uninstall instructions");
            var translatedUninstall = await EvaluateUiAsync("""
                (() => {
                    const matches = (instruction, action) =>
                        document.querySelector('#modal').innerText.includes(instruction) &&
                        [...document.querySelectorAll('#modal button')].some(button => button.innerText === action);
                    setLocale('en');
                    const english = matches('revoke its authorization in Diagnostics', 'Open Diagnostics');
                    setLocale('tw');
                    const traditionalChinese = matches('撤銷網路服務授權', '開啟診斷');
                    setLocale('zh');
                    hide();
                    return english && traditionalChinese ? 'ok' : 'missing translation';
                })()
                """);
            if (translatedUninstall?.ToString() != "ok")
                throw new InvalidOperationException("Missing macOS uninstall translation.");
            Console.WriteLine("PASS: native window title and uninstall guidance.");

            var yaml = JsonValue.Create(await File.ReadAllTextAsync(fixture))!.ToJsonString();
            await ExecuteUiAsync($$"""
                document.querySelector("#app button[onclick*='addSource()']").click();
                document.getElementById('url').value = {{yaml}};
                document.getElementById('url').dispatchEvent(new Event('input', {bubbles:true}));
                document.getElementById('readNodes').click();
                """);
            await WaitForUiAsync("document.getElementById('inCommit')?.disabled === false && !d.busy", "import preview ready to confirm");
            await ExecuteUiAsync("document.getElementById('inCommit').click()");
            await WaitForUiAsync("d.lines.length === 3 && !d.busy && Number.isInteger(d.port)", "imported lines and loopback port");
            using var runtime = System.Text.Json.JsonDocument.Parse(await session!.CurrentCore!.Control.GetStringAsync("configs"));
            if (!runtime.RootElement.GetProperty("unified-delay").GetBoolean())
                throw new InvalidOperationException("Packaged Core did not enable unified delay.");
            Console.WriteLine("PASS: running packaged Core reports unified-delay enabled.");
            var port = await EvaluateUiAsync("String(d.port)");
            var pid = session?.CoreProcessId ?? throw new InvalidOperationException("Core PID missing after import");
            Console.WriteLine($"Core evidence: {pid} {port}");
            Console.WriteLine("PASS: packaged WKWebView previewed and imported three synthetic lines.");
            await WaitForUiAsync($"d.runtime.build==={DesktopSession.MacBuild} && d.runtime.cpus>0 && d.runtime.web==='WKWebView' && appVersion==='{DesktopSession.MacVersion}' && appUpdateEntry().includes('{DesktopSession.MacVersion} · Build {DesktopSession.MacBuild}')",
                "native build and runtime details");
            var menuJson = (await EvaluateUiAsync("JSON.stringify({...d,ui:{...d.ui,Private:true,Mini:false}})"))?.ToString()
                ?? throw new InvalidOperationException("Missing menu state");
            await OnMainThreadAsync(() =>
            {
                UpdateDesktopStatus(menuJson);
                if (routeMenu == null || !routeMenu.Items.Any(x => x.Title.Contains("M1")) ||
                    routeMenu.Items.Any(x => x.Title.Contains("first") || x.Title.Contains("last")))
                    throw new InvalidOperationException("Private route menu exposed a node name or lost IDs");
                return true;
            });
            Console.WriteLine("PASS: packaged runtime version, update entry and private status menu.");

            await ExecuteUiAsync("""
                [...document.querySelectorAll('#hdr button')].find(b=>b.getAttribute('onclick')?.includes("go('lines')")).click();
                [...document.querySelectorAll('#speedQueueBar button')].find(b=>b.innerText.includes('测延迟')).click();
                """);
            await WaitForUiAsync("!!document.querySelector('#modal button[onclick*=confirmPlanR]')", "delay test confirmation");
            await ExecuteUiAsync("document.querySelector('#modal button[onclick*=confirmPlanR]').click()");
            var slowMarker = fixture + ".slow";
            await WaitUntilAsync(() => Task.FromResult(File.Exists(slowMarker)), "second live Core request");
            await WaitForUiAsync("d.speed.queue.running && d.speed.queue.done === 2", "parallel probes completed around the pending second line");
            await ExecuteUiAsync("[...document.querySelectorAll('#speedQueueBar button')].find(b=>b.innerText.includes('取消队列')).click()");
            await WaitForUiAsync("""
                !d.speed.queue.running && d.speed.queue.cancelled && d.speed.queue.done === 2 &&
                d.speed.queue.stages.M1 === '完成' && d.speed.queue.stages.M2 === '已取消' && d.speed.queue.stages.M3 === '完成'
                """, "cancelled queue and preserved result");
            await ExecuteUiAsync("[...document.querySelectorAll('#speedQueueBar button')].find(b=>b.innerText.includes('上次结果')).click()");
            await WaitForUiAsync("!!document.querySelector('.queue-results') && document.querySelector('#modal').innerText.includes('未完成 1')",
                "displayed saved queue results");
            Console.WriteLine("PASS: packaged WKWebView cancelled an in-flight Core probe and displayed preserved results.");

            await ExecuteUiAsync("""
                hide();
                planR(['M1'], '智能', 1);
                document.querySelector('#modal button[onclick*=confirmPlanR]').click();
                """);
            await WaitForUiAsync("d.speed.queue.smart && !d.speed.queue.running && d.speed.queue.bytes === 1048576",
                "routed Smart download and body cap");
            Console.WriteLine("PASS: packaged WKWebView ran Smart download against the routed loopback fixture.");
            await ExecuteUiAsync("send('favorite', {id:'M1'})");
            await WaitForUiAsync("node('M1').favorite", "saved favorite");

            await OnMainThreadAsync(() =>
            {
                if (window is not { IsVisible: true })
                    throw new InvalidOperationException("AppKit window is not visible before close");
                (window.StandardWindowButton(NSWindowButton.CloseButton) ?? throw new InvalidOperationException("Native close button missing")).PerformClick(this);
                return true;
            });
            await WaitUntilAsync(() => OnMainThreadAsync(() => window is { IsVisible: false } && session?.CoreProcessId == pid),
                "closed window with Core still running");
            await OnMainThreadAsync(() =>
            {
                (status?.Menu ?? throw new InvalidOperationException("Status menu missing")).PerformActionForItem(0);
                return true;
            });
            await WaitUntilAsync(() => OnMainThreadAsync(() => window is { IsVisible: true } && session?.CoreProcessId == pid),
                "window reopened from status menu");
            await WaitForUiAsync("d.lines.length === 3 && d.speed.queue.smart && d.speed.queue.bytes === 1048576", "state preserved after reopen");
            Console.WriteLine("PASS: AppKit close button hid the window and the status menu reopened it with the same Core and state.");

            await OnMainThreadAsync(() =>
            {
                (applicationMenu ?? throw new InvalidOperationException("Application menu missing")).PerformActionForItem(2);
                return true;
            });
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL: " + error);
            Environment.Exit(1);
        }
    }

    private async Task VerifyRestoredCoreAsync()
    {
        try
        {
            var port = await EvaluateUiAsync("String(d.port)");
            var pid = session?.CoreProcessId ?? throw new InvalidOperationException("Restored Core PID missing");
            Console.WriteLine($"Core evidence: {pid} {port}");
            await OnMainThreadAsync(() =>
            {
                (applicationMenu ?? throw new InvalidOperationException("Application menu missing")).PerformActionForItem(2);
                return true;
            });
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL restored app: " + error.Message);
            Environment.Exit(1);
        }
    }

    private async Task ExecuteUiAsync(string script) =>
        _ = await EvaluateUiAsync("(()=>{\n" + script + "\nreturn true;\n})()");
    private Task<NSObject> EvaluateUiAsync(string script) =>
        OnMainThreadAsync(() => web!.EvaluateJavaScriptAsync(script)).Unwrap();

    private Task WaitForUiAsync(string condition, string description) =>
        WaitUntilAsync(async () => await EvaluateUiAsync("Boolean(" + condition + ")") is NSNumber { BoolValue: true }, description);

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, string description)
    {
        var stop = DateTime.UtcNow.AddSeconds(12);
        while (DateTime.UtcNow < stop)
        {
            if (await condition()) return;
            await Task.Delay(50);
        }
        throw new TimeoutException(description);
    }

    private Task<T> OnMainThreadAsync<T>(Func<T> action)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        BeginInvokeOnMainThread(() =>
        {
            try { completion.SetResult(action()); }
            catch (Exception error) { completion.SetException(error); }
        });
        return completion.Task;
    }
}
