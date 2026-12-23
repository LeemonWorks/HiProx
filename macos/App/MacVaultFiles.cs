using AppKit;
using Foundation;
using Security;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

// Host side of the vault: a user-only folder under Application Support, native panels, and local
// snapshots encrypted with a keychain key (the macOS replacement for Windows DPAPI).
internal sealed class MacVaultFiles : IVaultFiles
{
    private const string Service = "com.leemonworks.hiprox.macos.phase1";
    private const string Account = "vault-snapshot-key";
    private const int Limit = 32 * 1024 * 1024 + 4096;

    public string Root { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Library", "Application Support", "HiProx Mac", "vault");

    public JsonObject? ReadProfile(string path) => new EncryptedProfileStore(path, Key).Load();

    public void WriteProfile(string path, JsonObject profile) => new EncryptedProfileStore(path, Key).Save(profile);

    public byte[] ReadFile(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length <= 0 || file.Length > Limit) throw new InvalidDataException("备份为空或超出大小限制");
        var bytes = new byte[checked((int)file.Length)];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new InvalidDataException("读取时文件发生变化，请重试");
        return bytes;
    }

    public void WriteFile(string path, byte[] bytes)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(parent);
        else Directory.CreateDirectory(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var temporary = Path.Combine(parent, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var file = new FileStream(temporary, options))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
            if (path.EndsWith(".hiprox", StringComparison.OrdinalIgnoreCase)) lastBackup = path;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
        }
    }

    private static NSSavePanel? SavePanel(string suggestedName)
    {
        var panel = NSSavePanel.SavePanel;
        if (panel is null) return null;
        panel.Title = suggestedName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? "导出网络诊断报告" : "导出 HiProx 密码加密备份";
        panel.NameFieldStringValue = suggestedName;
        panel.CanCreateDirectories = true;
        return panel;
    }

    private string? lastBackup;

    private static NSAlert PathDialog(string title, string path, bool saving)
    {
        var alert = new NSAlert
        {
            MessageText = title,
            InformativeText = saving ? "默认保存到「下载」。可修改文件名，或选择其他位置。"
                : "粘贴文件路径，或点「浏览」选择文件。",
            AccessoryView = new NSTextField(new CoreGraphics.CGRect(0, 0, 440, 26))
            {
                StringValue = path, PlaceholderString = "文件路径"
            }
        };
        alert.AddButton(saving ? "保存" : "打开");
        alert.AddButton("取消");
        alert.AddButton(saving ? "其他位置…" : "浏览…");
        return alert;
    }

    private static string CheckedPath(NSAlert dialog, bool saving)
    {
        var path = ((NSTextField)dialog.AccessoryView!).StringValue.Trim();
        if (!Path.IsPathFullyQualified(path) || Directory.Exists(path) ||
            (saving ? !Directory.Exists(Path.GetDirectoryName(path)) : !File.Exists(path)))
            throw new IOException("请检查文件路径。");
        return path;
    }

    internal static string? ChoosePath(string title, string? name = null, string? previous = null)
    {
        var initial = name is null ? previous ?? "" :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", name);
        using var alert = PathDialog(title, initial, name is not null);
        while (true)
        {
            var result = alert.RunModal();
            if (result == 1001) return null;
            if (result == 1002)
            {
                if (name is not null)
                {
                    using var save = SavePanel(name);
                    if (save is not null) return save.RunModal() == (nint)NSModalResponse.OK ? save.Url?.Path : null;
                }
                else
                {
                    using var open = NSOpenPanel.OpenPanel;
                    if (open is not null)
                    {
                        open.Title = title;
                        open.CanChooseFiles = true;
                        open.CanChooseDirectories = false;
                        open.AllowsMultipleSelection = false;
                        return open.RunModal() == (nint)NSModalResponse.OK ? open.Url?.Path : null;
                    }
                }
                alert.InformativeText = "系统选择器暂时不可用，请输入文件的完整路径。";
                continue;
            }
            if (result != 1000) return null;
            string path;
            try { path = CheckedPath(alert, name is not null); }
            catch (IOException error) { alert.InformativeText = error.Message; continue; }
            if (name is not null && File.Exists(path))
            {
                using var confirm = new NSAlert { MessageText = "替换已有文件？", InformativeText = path };
                confirm.AddButton("取消");
                confirm.AddButton("替换");
                if (confirm.RunModal() != 1001) continue;
            }
            return path;
        }
    }

    internal static void VerifyPanels()
    {
        var files = new MacVaultFiles();
        var folder = Directory.CreateTempSubdirectory("hiprox-panel-check-");
        var path = Path.Combine(folder.FullName, "HiProx-test.hiprox");
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var fixture = RandomNumberGenerator.GetBytes(256);
            Console.WriteLine($"Backup temporary folder ready in {elapsed.ElapsedMilliseconds} ms.");
            using (var save = PathDialog("保存备份", path, true))
            {
                Console.WriteLine($"Backup path dialog created in {elapsed.ElapsedMilliseconds} ms.");
                if (save.Buttons.Length != 3 || save.Buttons[0].Title != "保存") throw new IOException("保存入口异常");
                files.WriteFile(CheckedPath(save, true), fixture);
            }
            Console.WriteLine($"Backup save UI: native path and write in {elapsed.ElapsedMilliseconds} ms.");
            elapsed.Restart();
            using (var open = PathDialog("打开备份", path, false))
            {
                if (open.Buttons.Length != 3 || open.Buttons[0].Title != "打开") throw new IOException("打开入口异常");
                if (!files.ReadFile(CheckedPath(open, false)).SequenceEqual(fixture))
                    throw new IOException("备份读写不一致");
            }
            Console.WriteLine($"Backup open UI: native path and read in {elapsed.ElapsedMilliseconds} ms.");
            Console.WriteLine("PASS: AppKit backup save and open controls with a temporary file round trip.");
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

    public string? ChooseSave(string suggestedName) => OnMain(() =>
        ChoosePath(suggestedName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
            ? "导出网络诊断报告" : "导出加密备份", suggestedName));

    public string? ChooseOpen(string title) => OnMain(() =>
        ChoosePath(title, previous: File.Exists(lastBackup) ? lastBackup : null));

    // AppKit panels must run on the main thread; vault commands continue on a pool thread.
    private static T OnMain<T>(Func<T> action)
    {
        if (NSThread.IsMain) return action();
        var result = default(T)!;
        Exception? failure = null;
        using var done = new ManualResetEventSlim();
        NSApplication.SharedApplication.BeginInvokeOnMainThread(() =>
        {
            try { result = action(); }
            catch (Exception error) { failure = error; }
            finally { done.Set(); }
        });
        done.Wait();
        if (failure is not null) throw new IOException("无法显示文件选择窗口", failure);
        return result;
    }

    private static byte[] Key(bool create)
    {
        using var query = new SecRecord(SecKind.GenericPassword) { Service = Service, Account = Account };
        using var existing = SecKeyChain.QueryAsRecord(query, out var status);
        if (status == SecStatusCode.Success && existing?.ValueData is { Length: 32 } bytes) return bytes.ToArray();
        if (status != SecStatusCode.ItemNotFound || !create)
            throw new IOException("无法读取 HiProx 保险库的钥匙串密钥");
        var key = RandomNumberGenerator.GetBytes(32);
        using var value = NSData.FromArray(key);
        using var record = new SecRecord(SecKind.GenericPassword) { Service = Service, Account = Account, ValueData = value };
        var added = SecKeyChain.Add(record);
        if (added == SecStatusCode.Success) return key;
        CryptographicOperations.ZeroMemory(key);
        if (added == SecStatusCode.DuplicateItem) return Key(false);
        throw new IOException("无法将 HiProx 保险库密钥保存到钥匙串");
    }
}
