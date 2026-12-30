using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Identity;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Application.Workspaces;

public interface IWorkspaceImportAttachmentPreflight
{
    Task<WorkspaceImportAttachmentsCapacityDto> CheckAsync(WorkspaceImportAttachmentsRequestDto request, CancellationToken cancellationToken);
}

public sealed class WorkspaceImportAttachmentPreflight(
    IWorkspaceImportRepository repository, ICurrentUserAccessor currentUserAccessor,
    IAttachmentStorageUsageService storageUsage, IOptions<AttachmentOptions> options) : IWorkspaceImportAttachmentPreflight
{
    public async Task<WorkspaceImportAttachmentsCapacityDto> CheckAsync(WorkspaceImportAttachmentsRequestDto request, CancellationToken cancellationToken)
    {
        Validate(request);
        var user = currentUserAccessor.GetCurrentUser();
        var profileId = await repository.ResolveProfileAsync(new(user.Provider, user.SubjectId, user.DisplayName, user.Email, user.UserProfileId), cancellationToken);
        var counted = await repository.GetCountedAttachmentRetriesAsync(profileId,
            request.Attachments.Select(item => item.ClientUploadId).ToArray(), cancellationToken);
        var (additional, requiresNewUpload) = AdditionalBytes(request.Attachments, counted);
        var usage = await storageUsage.GetUsageAsync(profileId, profileId.ToString(), cancellationToken);
        if (requiresNewUpload && !usage.AttachmentsEnabled)
            throw new BillingFeatureDeniedException("attachments.enabled", "Attachments are not included in the current cloud access. Restore access before resuming the preserved move.");
        // Older import clients compare totals across batches. Keep their wire
        // capacity positive only when the independent profile opted out.
        var available = options.Value.UncappedAccount && usage.AttachmentsEnabled
            ? AttachmentStorageLimits.MaxTransferBytes : usage.AvailableBytes;
        // Check the shared ceiling without exposing other accounts' storage usage.
        // Each response reports only this batch's newly counted bytes. The shared
        // capacity check must also include earlier batches still awaiting upload.
        if (request.PriorUnreservedBytes < 0 || request.PriorUnreservedBytes > long.MaxValue - additional)
            throw Invalid();
        if (additional > available || !await storageUsage.HasInstallationCapacityAsync(
                additional + request.PriorUnreservedBytes, cancellationToken))
            throw new WorkspaceException("workspace_import_storage_unavailable",
                "The remaining preserved attachments exceed the verified storage allowance or attachments are not included. No further records were uploaded. Free space or restore access, then resume.");
        // Advisory snapshot only: uploads still reserve capacity under the account mutation lock.
        return new(additional, available);
    }

    private void Validate(WorkspaceImportAttachmentsRequestDto request)
    {
        if (request?.Attachments is null || request.Attachments.Count is 0 or > 10000)
            throw Invalid();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var maximumSize = options.Value.MaxFileSizeBytes > 0 ? options.Value.MaxFileSizeBytes : 150L * 1024 * 1024;
        foreach (var item in request.Attachments)
        {
            if (item is null || !ValidMetadata(item) || !keys.Add(item.ClientUploadId)
                || item.SizeBytes < 0 || item.SizeBytes > maximumSize)
                throw Invalid();
        }
    }

    private static bool ValidMetadata(WorkspaceImportAttachmentDto item) =>
        ValidText(item.ClientUploadId, 128) && ValidText(item.FileName, 260) && ValidText(item.ContentType, 120)
        && item.Sha256 is { Length: 64 } && item.Sha256.All(Uri.IsHexDigit);

    private static bool ValidText(string? value, int maximumLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maximumLength;

    private static (long Bytes, bool RequiresNewUpload) AdditionalBytes(IReadOnlyList<WorkspaceImportAttachmentDto> requested, IReadOnlyList<WorkspaceImportAttachmentDto> counted)
    {
        var groups = counted.ToLookup(item => item.ClientUploadId, StringComparer.Ordinal);
        long total = 0;
        var requiresNewUpload = false;
        foreach (var item in requested)
        {
            var matches = groups[item.ClientUploadId].ToArray();
            if (matches.Length == 0)
            {
                if (item.SizeBytes > long.MaxValue - total) throw Invalid();
                total += item.SizeBytes;
                requiresNewUpload = true; // Even a new zero-byte file requires attachment access.
                continue;
            }
            if (matches.Length != 1 || !SameUpload(item, matches[0]))
                throw new WorkspaceException(WorkspaceException.ImportPayloadConflict,
                    "A preserved attachment retry does not match its existing upload. Recovery requires review.");
        }
        return (total, requiresNewUpload);
    }

    private static bool SameUpload(WorkspaceImportAttachmentDto left, WorkspaceImportAttachmentDto right) =>
        left.SizeBytes == right.SizeBytes && left.FileName == right.FileName
        && left.ContentType.Equals(right.ContentType, StringComparison.OrdinalIgnoreCase)
        && left.Sha256.Equals(right.Sha256, StringComparison.OrdinalIgnoreCase);

    private static WorkspaceException Invalid() => new(WorkspaceException.ImportInvalid, "The preserved attachment manifest is invalid or exceeds the supported preflight size.");
}
