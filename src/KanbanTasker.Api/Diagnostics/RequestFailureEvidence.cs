using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using KanbanTasker.Api.Billing;
using KanbanTasker.Api.RateLimiting;

namespace KanbanTasker.Api.Diagnostics;

// ControllerBase.Problem adds extensions after its factory customization callback.
// Capture the finalized MVC value, never a serialized response body.
public sealed class RequestFailureEvidenceFilter : IAlwaysRunResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Result is ObjectResult { Value: ProblemDetails problem })
            RequestFailureEvidence.Capture(context.HttpContext, problem);
    }

    public void OnResultExecuted(ResultExecutedContext context) { }
}

public sealed record RequestFailureEvidence
{
    private RequestFailureEvidence(string code) => Code = code;

    public string Code { get; }

    public static void Capture(HttpContext context, ProblemDetails problem)
    {
        if ((problem.Status ?? context.Response.StatusCode) is < 500 or > 599)
            return;

        var candidate = problem.Extensions.TryGetValue("code", out var value) ? value as string : null;
        CaptureCode(context, candidate);
    }

    public static void CaptureCode(HttpContext context, string? code) =>
        context.Features.Set(new RequestFailureEvidence(NormalizeCode(code)));

    public static string NormalizeCode(string? code) => code switch
    {
        "billing_shared_cache_unavailable" or "billing_service_auth_unavailable" or
        "billing_rate_limit_unavailable" or "billing_unavailable" or "identity_cache_unavailable" or
        "billing_capacity_unavailable" or "billing_read_capacity_exceeded" or "billing_request_timeout" or
        "billing_service_unavailable" or "billing_cache_authority_unavailable" or
        "billing_access_refresh_required" or "billing_read_unavailable" or
        "billing_catalog_incomplete" or "billing_snapshot_transition" or
        "database_unavailable" or "paging_revision_unavailable" or "paging_catalog_preparing" or
        "paging_projection_preparing" or "paging_projection_capacity" or
        "request_protection_unavailable" or "runtime_ownership_unavailable" or "runtime_serving_unavailable" => code,
        _ => "unknown"
    };

    public static string Operation(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>()?.ControllerName switch
        {
            "Tasks" => "tasks",
            "Boards" => "boards",
            "Billing" => "billing",
            "Paging" => "paging",
            "Calendar" => "calendar",
            "Agenda" => "agenda",
            _ => "unknown"
        };
}

/// <summary>Local emission coverage only; exporter and ingestion loss remain unknown.</summary>
public sealed class RequestFailureEvidenceEmitter(ILoggerFactory factory, TimeProvider clock)
{
    private static readonly Meter Meter = new(KanbanApiMeters.Name);
    private static readonly Counter<long> Attempts = Meter.CreateCounter<long>("kanban_request_failure_evidence_attempted");
    private static readonly Counter<long> Emissions = Meter.CreateCounter<long>("kanban_request_failure_evidence_emitted");
    private static readonly Counter<long> Suppressions = Meter.CreateCounter<long>("kanban_request_failure_evidence_suppressed");
    private readonly ILogger logger = factory.CreateLogger(SafeTelemetry.FailureLogCategory);
    private readonly object gate = new();
    private long windowStarted = clock.GetTimestamp();
    private long attempted;
    private long emitted;
    private long suppressed;

    public void Record(HttpContext context, TimeSpan elapsed)
    {
        if (context.Response.StatusCode is < 500 or > 599)
            return;

        var reservation = ReserveEmission();
        Attempts.Add(1);
        if (!reservation.Emit)
        {
            Suppressions.Add(1);
            return;
        }
        Emissions.Add(1);
        Publish(context, elapsed, reservation);
    }

    private EmissionReservation ReserveEmission()
    {
        lock (gate)
        {
            if (clock.GetElapsedTime(windowStarted) >= TimeSpan.FromMinutes(1))
            {
                windowStarted = clock.GetTimestamp();
                attempted = emitted = suppressed = 0;
            }
            attempted++;
            if (emitted >= 32)
            {
                suppressed++;
                return new(false, attempted, emitted, suppressed);
            }
            emitted++;
            return new(true, attempted, emitted, suppressed);
        }
    }

    private void Publish(HttpContext context, TimeSpan elapsed, EmissionReservation reservation)
    {
        var trace = Activity.Current?.TraceId.ToString();
        var duration = double.IsFinite(elapsed.TotalMilliseconds)
            ? Math.Clamp(elapsed.TotalMilliseconds, 0, 3600000) : 0;
        var admission = ReadAdmission(Activity.Current);
        var occupancy = ReadOccupancy(Activity.Current, admission.Phase, admission.Limit);
        var code = context.Features.Get<RequestFailureEvidence>()?.Code ?? "unknown";
        var protection = code == "request_protection_unavailable"
            ? PostgresRateLimitDiagnostic.ReadRequestFailure(Activity.Current) : null;
        logger.LogWarning(
            "Request failure observed. StatusCode={StatusCode}; ProblemCode={ProblemCode}; Operation={Operation}; TraceId={TraceId}; DurationMs={DurationMs}; Attempted={Attempted}; Emitted={Emitted}; Suppressed={Suppressed}; LocalEmissionBounded={LocalEmissionBounded}; DownstreamCoverage={DownstreamCoverage}; AdmissionPhase={AdmissionPhase}; Active={Active}; Limit={Limit}; Preparing={Preparing}; Sending={Sending}; AdmissionSnapshot={AdmissionSnapshot}; ProtectionPhase={ProtectionPhase}; ProtectionReason={ProtectionReason}; ProtectionErrorFamily={ProtectionErrorFamily}; ProtectionSqlState={ProtectionSqlState}; ProtectionRejection={ProtectionRejection}; ProtectionQuarantineReset={ProtectionQuarantineReset}",
            context.Response.StatusCode, code,
            RequestFailureEvidence.Operation(context), trace, duration,
            reservation.Attempted, reservation.Emitted, reservation.Suppressed, true, "unknown",
            admission.Phase, admission.Active, admission.Limit, occupancy.Preparing, occupancy.Sending, occupancy.Snapshot,
            protection?.Phase ?? "unknown", protection?.Reason ?? "unknown", protection?.ErrorFamily ?? "unknown",
            protection?.SqlState ?? "unknown", protection?.Rejection ?? "unknown", protection?.QuarantineReset);
    }

    private readonly record struct EmissionReservation(bool Emit, long Attempted, long Emitted, long Suppressed);

    private static (string Phase, int? Active, int? Limit) ReadAdmission(Activity? activity)
    {
        if (activity?.GetTagItem(BillingAdmissionDiagnostic.PhaseTag) is string phase &&
            Enum.TryParse<BillingAdmissionPhase>(phase, out var parsed) && Enum.IsDefined(parsed) && parsed.ToString() == phase &&
            activity.GetTagItem(BillingAdmissionDiagnostic.ActiveTag) is int active &&
            activity.GetTagItem(BillingAdmissionDiagnostic.LimitTag) is int limit &&
            limit is >= 1 and <= 4096 && active >= 0 && active <= limit)
            return (phase, active, limit);

        return ("unknown", null, null);
    }

    private static (int? Preparing, int? Sending, string Snapshot) ReadOccupancy(
        Activity? activity, string phase, int? limit)
    {
        if (phase is not ("HttpRequest" or "HttpDiagnostic") || limit is null)
            return (null, null, "unknown");

        if (activity?.GetTagItem(BillingAdmissionDiagnostic.SnapshotTag) is "best-effort" &&
            activity.GetTagItem(BillingAdmissionDiagnostic.PreparingTag) is int preparing &&
            activity.GetTagItem(BillingAdmissionDiagnostic.SendingTag) is int sending &&
            preparing >= 0 && preparing <= limit && sending >= 0 && sending <= limit)
            return (preparing, sending, "best-effort");

        return (null, null, "unknown");
    }
}
