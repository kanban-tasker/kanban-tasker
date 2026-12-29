using System.Diagnostics.Metrics;
using KanbanTasker.Application.Billing;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Diagnostics;

public sealed class ApiAbuseEventLogger(
    ILogger<ApiAbuseEventLogger> logger,
    IOptionsMonitor<AbuseLoggingOptions> options) : IApiAbuseEventLogger
{
    private static readonly Meter Meter = new(KanbanApiMeters.Name);
    private static readonly Counter<long> Events = Meter.CreateCounter<long>("kanban_abuse_events_total");

    public void Record(
        HttpContext? context,
        string eventName,
        string status,
        string? feature = null,
        string? provider = null,
        string? clientKind = null,
        string? deviceType = null)
    {
        if (!options.CurrentValue.Enabled)
        {
            return;
        }

        var route = context is null ? "<none>" : SafeTelemetry.ResolveRoute(context);
        var method = context?.Request.Method ?? string.Empty;

        Events.Add(
            1,
            new KeyValuePair<string, object?>("event", eventName),
            new KeyValuePair<string, object?>("status", status),
            new KeyValuePair<string, object?>("feature", feature ?? string.Empty),
            new KeyValuePair<string, object?>("provider", provider ?? string.Empty),
            new KeyValuePair<string, object?>("client_kind", clientKind ?? string.Empty),
            new KeyValuePair<string, object?>("device_type", deviceType ?? string.Empty));

        logger.LogInformation(
            "Kanban abuse event {EventName}. Status={Status}; Feature={Feature}; Provider={Provider}; ClientKind={ClientKind}; DeviceType={DeviceType}; Method={Method}; Route={Route}",
            eventName,
            status,
            feature ?? "-",
            provider ?? "-",
            clientKind ?? "-",
            deviceType ?? "-",
            method,
            route);
    }

    public void RecordFeatureDenied(HttpContext? context, BillingFeatureDeniedException exception) =>
        Record(context, "feature_denied", exception.BillingState, exception.FeatureKey);

    public void RecordAttachmentDenied(HttpContext? context, string code) =>
        Record(context, "attachment_upload_denied", "denied", code);

    public void RecordRateLimited(HttpContext context)
    {
        Record(context, "rate_limited", "limited");
    }
}
