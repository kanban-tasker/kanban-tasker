using KanbanTasker.Application.Billing;

namespace KanbanTasker.Application.Attachments;

public static class AttachmentStorageLimits
{
    // Upload sessions and import preflights require a positive integer. Use the
    // largest exact JSON integer shared by browsers and native clients when the
    // operator has chosen no cap. Never allocate a buffer from this value.
    public const long MaxTransferBytes = 9_007_199_254_740_991L;

    public static long EffectiveLimit(AttachmentStoragePolicy policy, AttachmentOptions options)
    {
        if (policy.BillingEnabled && policy.StorageLimitBytes is { } limit)
            return Math.Max(0, limit);
        if (!policy.BillingEnabled && options.UncappedAccount)
            return 0;
        if (options.AccountQuotaBytes > 0)
            return options.AccountQuotaBytes;
        return options.WorkspaceQuotaBytes > 0 ? options.WorkspaceQuotaBytes : 1024L * 1024 * 1024;
    }
}
