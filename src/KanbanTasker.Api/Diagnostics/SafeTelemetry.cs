using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.Routing;

namespace KanbanTasker.Api.Diagnostics;

public static class SafeTelemetry
{
    public const string LogCategory = "KanbanTasker.Telemetry";
    public const string StagingForwardingLogCategory = "KanbanTasker.Telemetry.StagingForwarding";
    public const string FailureLogCategory = "KanbanTasker.Telemetry.Failure";
    public const string TraceHeader = "X-Kanban-Trace-Id";
    private static readonly object HandledProblemCodeKey = new();

    public static readonly ActivitySource ActivitySource = new(KanbanApiMeters.Name);
    private static readonly Meter Meter = new(KanbanApiMeters.Name);
    private static readonly Counter<long> BillingRequests =
        Meter.CreateCounter<long>("kanban_billing_requests_total");
    private static readonly Histogram<double> BillingDuration =
        Meter.CreateHistogram<double>("kanban_billing_request_duration_ms");
    private static readonly Counter<long> WorkerRuns =
        Meter.CreateCounter<long>("kanban_worker_runs_total");
    private static readonly Histogram<double> WorkerDuration =
        Meter.CreateHistogram<double>("kanban_worker_run_duration_ms");
    private static readonly Counter<long> Startup =
        Meter.CreateCounter<long>("kanban_startup_total");

    public static void RecordBilling(string operation, string outcome, TimeSpan duration, string? problemCode = null)
    {
        var tags = new TagList
        {
            { "operation", NormalizeBillingOperation(operation) },
            { "outcome", NormalizeOutcome(outcome) },
            { "problem_code", NormalizeBillingProblemCode(problemCode) }
        };
        BillingRequests.Add(1, tags);
        BillingDuration.Record(duration.TotalMilliseconds, tags);
    }

    public static void RecordWorker(string worker, string outcome, TimeSpan duration, int attemptCount = 1)
    {
        var tags = new TagList
        {
            { "worker", NormalizeWorker(worker) },
            { "outcome", NormalizeOutcome(outcome) }
        };
        WorkerRuns.Add(1, tags);
        WorkerDuration.Record(duration.TotalMilliseconds, tags);

        using var activity = ActivitySource.StartActivity("background.worker", ActivityKind.Internal);
        activity?.SetTag("worker.name", NormalizeWorker(worker));
        activity?.SetTag("worker.outcome", NormalizeOutcome(outcome));
        activity?.SetTag("worker.attempt_count", Math.Max(1, attemptCount));
    }

    public static void RecordStartup(string outcome)
    {
        Startup.Add(1, new KeyValuePair<string, object?>("outcome", NormalizeOutcome(outcome)));
    }

    public static string ResolveRoute(HttpContext context)
    {
        if (context.GetEndpoint() is RouteEndpoint routeEndpoint)
        {
            var template = routeEndpoint.RoutePattern.RawText;
            return string.IsNullOrWhiteSpace(template) ? "/" : template;
        }

        return "<unmatched>";
    }

    public static string TraceId(HttpContext context) =>
        Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;

    public static string ExceptionType(Exception? exception) =>
        exception?.GetType().Name ?? "none";

    public static string ErrorCode(Exception? exception) =>
        exception is null ? "none" : "unexpected_error";

    public static string ErrorCode(HttpContext context, Exception? exception) =>
        exception is not null ? ErrorCode(exception) :
        context.Items.TryGetValue(HandledProblemCodeKey, out var value) && value is string code
            ? code : ErrorCode(exception);

    public static void RecordHandledProblem(HttpContext context, string? code)
    {
        var safeCode = NormalizeHandledProblemCode(code);
        context.Items[HandledProblemCodeKey] = safeCode;
        Activity.Current?.SetTag("kanban.error_code", safeCode);
    }

    public static string NormalizeHandledProblemCode(string? code) => code switch
    {
        "billing_capacity_unavailable" or "billing_shared_cache_unavailable" or
        "billing_read_capacity_exceeded" or "billing_catalog_incomplete" or
        "billing_service_auth_unavailable" or "billing_cache_authority_unavailable" or
        "billing_access_refresh_required" or "billing_read_unavailable" or
        "billing_rate_limit_unavailable" or "billing_service_unavailable" or
        "billing_request_timeout" or "billing_snapshot_transition" or
        "paging_revision_unavailable" or "paging_catalog_preparing" or
        "paging_projection_preparing" or "paging_projection_capacity" => code,
        _ => "other"
    };

    public static string SanitizeStackFrames(Exception? exception)
    {
        if (exception is null)
        {
            return "none";
        }

        var frames = new StackTrace(exception, false).GetFrames();
        if (frames is null || frames.Length == 0)
        {
            return "unavailable";
        }

        return string.Join(
            ';',
            frames
                .Take(12)
                .Select(frame =>
                {
                    var method = frame.GetMethod();
                    var declaringType = method?.DeclaringType?.FullName ?? "unknown";
                    return $"{declaringType}.{method?.Name ?? "unknown"}";
                }));
    }

    public static string NormalizeBillingOperation(string operation)
    {
        if (string.IsNullOrWhiteSpace(operation))
        {
            return "unknown";
        }

        return operation switch
        {
            "token" or "plans" or "status" or "entitlements" or "checkout.create" or
            "checkout.finalize" or "portal.create" or "account.contact" or "account.delete" or
            "usage.quote" or "usage.reserve" or "usage.commit" or "usage.release" or
            "usage.summary" or "apple.verify" or "google_play.catalog" or
            "google_play.purchase_context" or "google_play.verify" or
            "events.subscribe" => operation,
            _ => "other"
        };
    }

    public static string NormalizeBillingProblemCode(string? problemCode)
    {
        if (string.IsNullOrWhiteSpace(problemCode))
        {
            return "none";
        }

        return problemCode switch
        {
            "billing_service_scope_missing" or "billing_service_auth_unavailable" or
            "billing_request_timeout" or "billing_service_unavailable" or
            "test_purchase_not_authorized" => problemCode,
            _ => "other"
        };
    }

    public static string NormalizeWorker(string worker) =>
        worker switch
        {
            "attachment-upload-cleanup" or "attachment-blob-deletion" or
            "workspace-lifecycle" or "email-outbox" or "feedback-screenshot-cleanup" or
            "feedback-email-recovery" or "task-reminder" or "account-deletion" => worker,
            _ => "other"
        };

    public static string NormalizeOutcome(string outcome) =>
        outcome switch
        {
            "success" or "not_due" or "transient_failure" or "terminal_failure" or "canceled" or
            "timeout" or "unavailable" or "server_error" or "auth_failure" or
            "client_error" => outcome,
            _ => "unknown"
        };
}
