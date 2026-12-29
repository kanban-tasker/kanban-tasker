using KanbanTasker.Application.Billing;

namespace KanbanTasker.Application.Attachments;

public static class AttachmentStorageLimits
{
    public static long EffectiveLimit(AttachmentStoragePolicy policy, AttachmentOptions options)
    {
        if (policy.BillingEnabled && policy.StorageLimitBytes is { } limit)
            return Math.Max(0, limit);
        if (options.AccountQuotaBytes > 0)
            return options.AccountQuotaBytes;
        return options.WorkspaceQuotaBytes > 0 ? options.WorkspaceQuotaBytes : 1024L * 1024 * 1024;
    }
}
