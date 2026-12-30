using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Api.Client;
using KanbanTasker.DataAccess.Database;
using KanbanTasker.Services.CloudMigration;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.CloudUpgrade;

public sealed class CloudMigrationApiTransport(KanbanApiClient apiClient, IClientBillingService billingService,
    string databasePath, string verificationRoot, Func<CancellationToken, Task<string>> getOwnedToken,
    ClientBillingAccountContext account, bool showHostedPlans = false) : ICloudMigrationTransport
{
    public async Task<CloudMigrationBinding> GetBindingAsync(CancellationToken cancellationToken)
    {
        var user = await apiClient.GetCurrentUserAsync(cancellationToken, await getOwnedToken(cancellationToken))
            ?? throw new UnauthorizedAccessException("Sign in to the original Kanban account to resume the preserved move.");
        var identity = await LocalMigrationDatabaseArchive.ReadIdentityAsync(databasePath, cancellationToken)
            ?? throw new InvalidDataException("The original local database identity is missing. Recovery requires review.");
        return new(user.Id, apiClient.ApiOrigin, identity);
    }

    public async Task<WorkspaceImportOperationResponseDto?> FindReceiptAsync(Guid operationId, CancellationToken cancellationToken) =>
        await apiClient.GetWorkspaceImportOperationAsync(operationId, cancellationToken, await getOwnedToken(cancellationToken));

    public async Task<WorkspaceImportOperationResponseDto> ImportAsync(WorkspaceImportOperationRequestDto request, CancellationToken cancellationToken) =>
        await apiClient.ImportWorkspaceOperationAsync(request, cancellationToken, await getOwnedToken(cancellationToken));

    public async Task CheckRemainingCapacityAsync(IReadOnlyList<WorkspaceImportRequestDto> remaining,
        IReadOnlyList<CloudMigrationAttachmentCheckpoint> pendingAttachments, CancellationToken cancellationToken)
    {
        var snapshot = await billingService.RefreshCloudAsync(true, cancellationToken, account);
        var incoming = CloudMigrationUsage.Count(remaining);
        // Only the server can distinguish new files from uncertain active/reserved retries.
        // Its attachment preflight enforces access for new uploads, including zero-byte files.
        incoming.AttachmentCount = 0;
        var reason = CloudMigrationPreflight.GetBlockReason(incoming, snapshot, showHostedPlans);
        if (reason is not null) throw new InvalidOperationException(reason);
        await CheckAttachmentCapacityAsync(pendingAttachments, cancellationToken);
        if (remaining.Count == 0) return;
        // The server owns reuse eligibility, including empty workspaces already claimed by another receipt.
        // This is a preflight snapshot; every actual import rechecks capacity under its account lock.
        var existing = await apiClient.GetWorkspaceImportCapacityAsync(cancellationToken, await getOwnedToken(cancellationToken));
        var total = new LocalCloudMigrationAnalysis
        {
            WorkspaceCount = checked(existing.Workspaces + incoming.WorkspaceCount - Math.Min(existing.ReusableWorkspaces, incoming.WorkspaceCount)),
            BoardCount = checked(existing.Boards + incoming.BoardCount),
            TaskCount = checked(existing.Tasks + incoming.TaskCount),
            ListCount = checked(existing.Lists + incoming.ListCount),
            ListItemCount = checked(existing.ListItems + incoming.ListItemCount)
        };
        // Existing attachments never become a new upload requirement merely because a plan changed.
        total.AttachmentCount = incoming.AttachmentCount;
        reason = CloudMigrationPreflight.GetBlockReason(total, snapshot, showHostedPlans);
        if (reason is not null)
            throw new InvalidOperationException("Existing cloud data plus the remaining preserved data exceeds the verified allowance. " + reason);
    }

    private async Task CheckAttachmentCapacityAsync(IReadOnlyList<CloudMigrationAttachmentCheckpoint> attachments, CancellationToken cancellationToken)
    {
        if (attachments.Select(item => item.ClientUploadId).Distinct(StringComparer.Ordinal).Count() != attachments.Count)
            throw new InvalidDataException("The preserved attachment retry identities are not unique.");
        long additional = 0;
        var available = long.MaxValue;
        foreach (var batch in attachments.Chunk(10000))
        {
            var request = new WorkspaceImportAttachmentsRequestDto(batch.Select(item =>
                new WorkspaceImportAttachmentDto(item.ClientUploadId, item.FileName, item.ContentType, item.SizeBytes, item.Sha256)).ToArray())
            {
                PriorUnreservedBytes = showHostedPlans ? 0 : additional
            };
            var capacity = await apiClient.CheckWorkspaceImportAttachmentsAsync(request, cancellationToken, await getOwnedToken(cancellationToken));
            if (capacity.AdditionalBytes < 0 || capacity.AvailableBytes < 0)
                throw new InvalidDataException("Cloud attachment capacity could not be verified.");
            additional = checked(additional + capacity.AdditionalBytes);
            available = Math.Min(available, capacity.AvailableBytes);
            // Each response excludes its already-counted retries; the full unreserved total must fit, not just each batch.
            if (additional > available)
                throw new InvalidOperationException("The remaining preserved attachments exceed the verified storage allowance. Free space and resume the move.");
        }
    }

    public async Task<int> UploadAndVerifyAttachmentAsync(int workspaceId, int taskId, CloudMigrationAttachmentCheckpoint attachment, string preservedPath, CancellationToken cancellationToken)
    {
        await using var content = File.OpenRead(preservedPath);
        var uploaded = await apiClient.UploadAttachmentAsync(workspaceId, taskId, content, attachment.FileName, attachment.ContentType,
            attachment.ClientUploadId, (Action<AttachmentTransferProgress>?)null, cancellationToken, expectedSha256: attachment.Sha256,
            accountAccessToken: await getOwnedToken(cancellationToken));
        if (uploaded.UploadStatus != "active" || uploaded.SizeBytes != attachment.SizeBytes)
            throw new InvalidDataException("The required attachment has not been confirmed active with the expected size.");
        await VerifyAttachmentAsync(workspaceId, taskId, uploaded.Id, attachment.Sha256, attachment.SizeBytes, cancellationToken);
        return uploaded.Id;
    }

    public async Task VerifyAttachmentAsync(int workspaceId, int taskId, int attachmentId, string expectedSha256, long expectedSize, CancellationToken cancellationToken)
    {
        // Public attachment DTOs intentionally omit internal checksums. Verify the authorized download itself.
        Directory.CreateDirectory(verificationRoot);
        var temporary = Path.Combine(verificationRoot, $"verify-{Guid.NewGuid():N}.tmp");
        await using var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        await apiClient.DownloadAttachmentAsync(workspaceId, taskId, attachmentId, file, cancellationToken, await getOwnedToken(cancellationToken));
        if (file.Length != expectedSize) throw new InvalidDataException("The cloud attachment size does not match the preserved file.");
        file.Position = 0;
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancellationToken));
        if (!hash.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The cloud attachment checksum does not match the preserved file.");
    }
}
