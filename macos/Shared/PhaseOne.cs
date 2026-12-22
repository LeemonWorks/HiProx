namespace HiProx.PhaseOne;

public record ImportResult(IReadOnlyList<Dictionary<string, object>> Lines, IReadOnlyList<string> Errors);

public static class SubscriptionImport
{
    public static ImportResult Parse(string text)
    {
        var errors = new List<string>();
        var lines = ImportCodec.Parse(text, errors);
        return new ImportResult(lines, errors);
    }
}
