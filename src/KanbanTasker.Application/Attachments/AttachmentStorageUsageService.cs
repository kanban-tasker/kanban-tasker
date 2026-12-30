using System.Diagnostics;
using System.Diagnostics.Metrics;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Diagnostics;
using KanbanTasker.DataAccess;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;
using KanbanTasker.DataAccess.Queries;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Application.Attachments;

public sealed class AttachmentStorageUsageService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IBillingFeatureGate billingFeatureGate,
    IOptions<AttachmentOptions> options) : IAttachmentStorageUsageService
{
    private static readonly Meter Meter = new(KanbanApplicationMeters.Name);
    private static readonly Histogram<double> MetadataDuration =
        Meter.CreateHistogram<double>("kanban_attachment_metadata_duration_ms");

    public async Task<AttachmentStorageUsageDto> GetUsageAsync(
        int userProfileId,
        string accountId,
        CancellationToken cancellationToken = default)
    {
        var policy = await billingFeatureGate.GetAttachmentStoragePolicyAsync(accountId, cancellationToken);
        var started = Stopwatch.GetTimestamp();
        var usage = await GetMetadataUsageAsync(userProfileId, cancellationToken);
        try { MetadataDuration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds); }
        catch { /* Telemetry cannot change a storage quota decision. */ }
        var limitBytes = AttachmentStorageLimits.EffectiveLimit(policy, options.Value);
        var totalReserved = usage.UsedBytes + usage.ReservedBytes;
        var availableBytes = Math.Max(0, limitBytes - totalReserved);
        var percentUsed = limitBytes <= 0
            ? 0
            : Math.Min(100, Math.Round(totalReserved * 100d / limitBytes, 2));

        return new AttachmentStorageUsageDto(
            usage.UsedBytes,
            usage.ReservedBytes,
            limitBytes,
            availableBytes,
            policy.AttachmentsEnabled,
            percentUsed);
    }

    public async Task EnsureUploadAllowedAsync(
        int userProfileId,
        string accountId,
        long uploadSizeBytes,
        CancellationToken cancellationToken = default)
    {
        var usage = await GetUsageAsync(userProfileId, accountId, cancellationToken);
        if (!usage.AttachmentsEnabled)
        {
            throw new AttachmentOperationException(
                "attachments_not_included",
                "Attachments are unavailable for this account.");
        }

        // Keep the aggregate representable even when the operator does not set a quota.
        var limit = usage.LimitBytes > 0 ? usage.LimitBytes : long.MaxValue;
        if (uploadSizeBytes > limit - usage.UsedBytes - usage.ReservedBytes)
        {
            throw new AttachmentOperationException(
                "quota_exceeded",
                "This account has reached its attachment storage limit.");
        }
    }

    public async Task<bool> HasInstallationCapacityAsync(long additionalBytes, CancellationToken cancellationToken = default)
    {
        if (!options.Value.CheckInstallationOnImport || additionalBytes <= 0) return true;
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var allocated = await AttachmentUsageQueries.ReadInstallationBytesAsync(db, cancellationToken);
        return additionalBytes <= options.Value.InstallationQuotaBytes - allocated;
    }

    private async Task<AttachmentMetadataUsage> GetMetadataUsageAsync(
        int userProfileId,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await AttachmentUsageQueries.ReadAsync(db, userProfileId, cancellationToken);
    }

}
