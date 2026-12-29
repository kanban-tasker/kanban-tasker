using System.Diagnostics;
using KanbanTasker.Api.Diagnostics;

namespace KanbanTasker.Api.Billing;

/// <summary>Fixed cache failures only; local emission does not establish downstream coverage.</summary>
internal sealed class BillingReadFailureDiagnostic
{
    private readonly ILogger logger;
    private readonly TimeProvider clock;
    private readonly object gate = new();
    private long windowStarted;
    private int emitted;

    private BillingReadFailureDiagnostic(ILogger logger, TimeProvider clock)
    {
        this.logger = logger;
        this.clock = clock;
        windowStarted = clock.GetTimestamp();
    }

    internal static BillingReadFailureDiagnostic? Create(ILoggerFactory? factory, TimeProvider? clock = null)
    {
        try
        {
            return factory is null ? null : new(factory.CreateLogger(SafeTelemetry.FailureLogCategory), clock ?? TimeProvider.System);
        }
        catch { return null; }
    }

    internal void Report(RedisBillingReadFailureKind kind)
    {
        try
        {
            if (!Enum.IsDefined(kind)) return;
            lock (gate)
            {
                if (clock.GetElapsedTime(windowStarted) >= TimeSpan.FromMinutes(1))
                {
                    windowStarted = clock.GetTimestamp();
                    emitted = 0;
                }
                if (emitted >= 32) return;
                emitted++;
            }
            logger.LogWarning(new EventId(2111, "SharedBillingReadFailure"),
                "Shared Billing read failed. FailureKind={FailureKind}; TraceId={TraceId}",
                kind, Activity.Current?.TraceId.ToHexString());
        }
        catch { /* Diagnostic failure cannot replace the original cache result. */ }
    }
}
