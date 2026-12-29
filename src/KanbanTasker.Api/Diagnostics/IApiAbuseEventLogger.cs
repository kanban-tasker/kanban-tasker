using KanbanTasker.Application.Billing;

namespace KanbanTasker.Api.Diagnostics;

public interface IApiAbuseEventLogger
{
    void Record(
        HttpContext? context,
        string eventName,
        string status,
        string? feature = null,
        string? provider = null,
        string? clientKind = null,
        string? deviceType = null);

    void RecordFeatureDenied(HttpContext? context, BillingFeatureDeniedException exception);

    void RecordAttachmentDenied(HttpContext? context, string code);

    void RecordRateLimited(HttpContext context);
}
