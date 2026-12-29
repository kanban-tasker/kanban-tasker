using System.Diagnostics;
using System.Net;

namespace KanbanTasker.Api.Client;

internal static class CatalogPreparationRead
{
    // Preparation is an explicit read state, not authority to retry writes or throttled requests.
    internal static async Task<T> ReadAsync<T>(Func<Task<T>> read, CancellationToken cancellationToken,
        Func<TimeSpan, CancellationToken, Task>? pause = null)
    {
        var waited = TimeSpan.Zero;
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var result = await read();
                cancellationToken.ThrowIfCancellationRequested();
                return result;
            }
            catch (KanbanApiException exception) when (CanWait(exception, attempt, waited))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var delay = exception.RetryAfter!.Value;
                await (pause is null ? WaitAtLeastAsync(delay, cancellationToken) : pause(delay, cancellationToken));
                waited += delay;
            }
        }
    }

    private static async Task WaitAtLeastAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < delay)
        {
            var remaining = delay - watch.Elapsed;
            // Timer granularity can finish a delay slightly early, especially on Windows.
            await Task.Delay(remaining < TimeSpan.FromMilliseconds(1)
                ? TimeSpan.FromMilliseconds(1) : remaining, cancellationToken);
        }
    }

    private static bool CanWait(KanbanApiException exception, int attempt, TimeSpan waited) =>
        attempt < 3 && exception.StatusCode == HttpStatusCode.ServiceUnavailable
        && exception.Code == "paging_catalog_preparing"
        && exception.RetryAfter is { } delay && delay >= TimeSpan.FromSeconds(1)
        && delay <= TimeSpan.FromSeconds(30) - waited;
}
