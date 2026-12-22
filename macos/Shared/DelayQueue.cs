using System.Net.Http;

namespace HiProx.PhaseOne;

public static class DelayQueue
{
    // Sequential on purpose: one probe at a time, ending as soon as cancellation is requested.
    public static async Task RunAsync(IReadOnlyList<string> ids, Func<string, CancellationToken, Task<int>> measure,
        Action<string, int?> report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(measure);
        ArgumentNullException.ThrowIfNull(report);

        foreach (var id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int? delay;
            try
            {
                delay = await measure(id, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TimeoutException or OperationCanceledException or InvalidDataException or JsonException)
            {
                delay = null;
            }
            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(cancellationToken);
            report(id, delay);
        }
    }
}
