namespace KanbanTasker.Diagnostics;

/// <summary>One bounded pass per launch. Never retries an unapproved, declined, sent or expired report.</summary>
public sealed class ApprovedReportRetry(IncidentStore store, Func<Guid, CancellationToken, Task<bool>> send)
{
    public const int MaximumPerPass = 3;
    private int running;

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref running, 1) != 0) return;
        try
        {
            foreach (var record in store.Approved().Take(MaximumPerPass))
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Re-read consent in the uploader immediately before sending.
                await send(record.Report.ReportId, cancellationToken);
            }
        }
        finally { Volatile.Write(ref running, 0); }
    }
}
