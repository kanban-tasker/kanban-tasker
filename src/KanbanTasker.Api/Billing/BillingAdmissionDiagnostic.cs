using System.Diagnostics;
using KanbanTasker.Api.Diagnostics;

namespace KanbanTasker.Api.Billing;

internal enum BillingAdmissionPhase
{
    HttpRequest,
    HttpDiagnostic,
    LocalReader,
    LocalFlight,
    SharedReader,
    SharedPrepareFill,
    SharedClaimFill
}

/// <summary>Failure-only local admission observations; never account, key, or provider data.</summary>
internal static class BillingAdmissionDiagnostic
{
    internal const string PhaseTag = "kanban.failure.admission.phase";
    internal const string ActiveTag = "kanban.failure.admission.active";
    internal const string LimitTag = "kanban.failure.admission.limit";
    internal const string PreparingTag = "kanban.failure.admission.preparing";
    internal const string SendingTag = "kanban.failure.admission.sending";
    internal const string SnapshotTag = "kanban.failure.admission.snapshot";
    internal static ILogger? CreateLogger(ILoggerFactory? factory)
    {
        try { return factory?.CreateLogger(SafeTelemetry.LogCategory); }
        catch { return null; }
    }

    internal static void Report(ILogger? logger, BillingAdmissionPhase phase, int active, int limit,
        int? preparing = null, int? sending = null)
    {
        try
        {
            if (!Enum.IsDefined(phase) || limit is < 1 or > 4096) return;
            Activity.Current?.SetTag(PhaseTag, phase.ToString());
            Activity.Current?.SetTag(ActiveTag, Math.Clamp(active, 0, limit));
            Activity.Current?.SetTag(LimitTag, limit);
            var hasOccupancy = phase is BillingAdmissionPhase.HttpRequest or BillingAdmissionPhase.HttpDiagnostic
                && preparing is >= 0 && preparing <= limit && sending is >= 0 && sending <= limit;
            Activity.Current?.SetTag(PreparingTag, hasOccupancy ? preparing : null);
            Activity.Current?.SetTag(SendingTag, hasOccupancy ? sending : null);
            Activity.Current?.SetTag(SnapshotTag, hasOccupancy ? "best-effort" : null);
            logger?.LogWarning(new EventId(2122, "BillingAdmissionRejected"),
                "Billing admission rejected. AdmissionPhase={AdmissionPhase}; Active={Active}; Limit={Limit}; TraceId={TraceId}",
                phase.ToString(), Math.Clamp(active, 0, limit), limit, Activity.Current?.TraceId.ToHexString());
        }
        catch { /* Diagnostics must not replace the original rejection or retain admission. */ }
    }
}
