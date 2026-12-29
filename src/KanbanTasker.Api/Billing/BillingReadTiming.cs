using System.Diagnostics;
using System.Diagnostics.Metrics;
using KanbanTasker.Api.Diagnostics;

namespace KanbanTasker.Api.Billing;

internal enum BillingReadPhase { RefillOwner, CompletedWait, GenerationCheck, UsageInvalidation, UsageRetry, RefillRetry }

/// <summary>Nested durations, not additive. No keys, account information or payloads.</summary>
internal readonly struct BillingReadTiming(BillingReadPhase phase) : IDisposable
{
    private static readonly Meter Meter = new(KanbanApiMeters.Name);
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("kanban_billing_read_duration_ms");
    private readonly long started = Stopwatch.GetTimestamp();

    public void Dispose() => Record(phase, started);

    public static void Record(BillingReadPhase phase, long started)
    {
        if (!Duration.Enabled) return;
        try
        {
            Duration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                new KeyValuePair<string, object?>("phase", phase.ToString()));
        }
        catch { /* An exporter must not change the result of a Billing read. */ }
    }
}
