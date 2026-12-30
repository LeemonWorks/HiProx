using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

internal sealed class TunDiagnostic
{
    private readonly List<string> rows = [];

    internal string Id { get; } = Guid.NewGuid().ToString("N");

    internal void Record(string stage, int? pid = null, string? detail = null, Exception? error = null)
    {
        var row = new JsonObject
        {
            ["utc"] = DateTimeOffset.UtcNow.ToString("O"),
            ["attempt"] = Id,
            ["stage"] = stage,
            ["pid"] = pid,
            ["detail"] = detail,
            ["exception"] = error?.ToString()
        };
        lock (rows) rows.Add(row.ToJsonString());
    }

    internal void Save(string path)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, ".tun-" + Id + ".tmp");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            lock (rows)
            {
                using var writer = new StreamWriter(new FileStream(temporary, options));
                foreach (var row in rows) writer.WriteLine(row);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
