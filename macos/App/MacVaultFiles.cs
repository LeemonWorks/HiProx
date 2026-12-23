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

    private static NSAlert PathDialog(string title, string path)
    {
        var alert = new NSAlert
        {
            MessageText = title,
            InformativeText = "系统文件选择器暂时不可用，请输入完整文件路径。",
            AccessoryView = new NSTextField(new CoreGraphics.CGRect(0, 0, 440, 26)) { StringValue = path }
        };
        alert.AddButton("确认");
        alert.AddButton("取消");
        return alert;
    }

    internal static string? ChoosePath(string title, string? name = null)
    {
        var initial = name is null ? "" : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", name);
        using var alert = PathDialog(title, initial);
        if (alert.RunModal() != 1000) return null;
        var path = ((NSTextField)alert.AccessoryView!).StringValue.Trim();
        if (!Path.IsPathFullyQualified(path) || Directory.Exists(path) ||
            (name is null ? !File.Exists(path) : !Directory.Exists(Path.GetDirectoryName(path))))
            throw new IOException("请检查文件路径。");
        if (name is not null && File.Exists(path))
        {
            using var confirm = new NSAlert { MessageText = "替换已有文件？", InformativeText = path };
            confirm.AddButton("取消");
            confirm.AddButton("替换");
            if (confirm.RunModal() != 1001) return null;
        }
        return path;
    }

    internal static void VerifyPanels()
    {
        var files = new MacVaultFiles();
        var folder = Directory.CreateTempSubdirectory("hiprox-panel-check-");
        const string name = "HiProx-test.hiprox";
        var path = Path.Combine(folder.FullName, name);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using (var save = SavePanel(name))
            {
                if (save is null) VerifyPathDialog("保存备份", path);
                else if (save.NameFieldStringValue != name) throw new IOException("保存面板文件名不匹配");
                Console.WriteLine($"Backup save UI: {(save is null ? "NSAlert path" : "NSSavePanel")} in {elapsed.ElapsedMilliseconds} ms.");
            }
            var fixture = RandomNumberGenerator.GetBytes(256);
            files.WriteFile(path, fixture);
            elapsed.Restart();
            using (var open = NSOpenPanel.OpenPanel)
            {
                if (open is null) VerifyPathDialog("打开备份", path);
                else
                {
                    open.CanChooseFiles = true;
                    open.CanChooseDirectories = false;
                    if (!open.CanChooseFiles) throw new IOException("打开面板无法选择文件");
                }
                Console.WriteLine($"Backup open UI: {(open is null ? "NSAlert path" : "NSOpenPanel")} in {elapsed.ElapsedMilliseconds} ms.");
            }
            if (!files.ReadFile(path).SequenceEqual(fixture)) throw new IOException("备份读写不一致");
            Console.WriteLine("PASS: AppKit backup save and open controls with a temporary file round trip.");
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

    private static void VerifyPathDialog(string title, string path)
    {
        using var dialog = PathDialog(title, path);
        if (dialog.AccessoryView is not NSTextField field || field.StringValue != path || dialog.Buttons.Length != 2)
            throw new IOException("文件路径输入框未正确初始化。");
    }

    public string? ChooseSave(string suggestedName) => OnMain(() =>
    {
        using var panel = SavePanel(suggestedName);
        if (panel is null) return ChoosePath("保存文件", suggestedName);
        return panel.RunModal() == (nint)NSModalResponse.OK ? panel.Url?.Path : null;
    });

    public string? ChooseOpen(string title) => OnMain(() =>
    {
        using var panel = NSOpenPanel.OpenPanel;
        if (panel is null) return ChoosePath(title);
        panel.Title = title;
        panel.CanChooseFiles = true;
        panel.CanChooseDirectories = false;
        panel.AllowsMultipleSelection = false;
        return panel.RunModal() == (nint)NSModalResponse.OK ? panel.Urls?.FirstOrDefault()?.Path : null;
    });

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
