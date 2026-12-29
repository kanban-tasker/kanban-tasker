using System.Text.Json;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Services.CloudMigration;

/// <summary>Resumes only preserved exports. The server receipt, not a device-wide ID list, proves record import.</summary>
public sealed class CloudMigrationTransfer(CloudMigrationAttemptStore store, ICloudMigrationTransport transport)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task RunAsync(
        CloudMigrationAttempt attempt,
        Func<CancellationToken, Task> cloudHandoff,
        IProgress<CloudMigrationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await using var lease = store.AcquireTransferLease();
        await RequireOwnerAsync(attempt, cancellationToken);
        var payloads = await ReadPreservedPayloadsAsync(attempt, cancellationToken);
        await ReconcileReceiptsAsync(attempt, payloads, cancellationToken);
        if (attempt.Phase == CloudMigrationPhase.Completed)
        {
            // A later settings write can fail after durable completion and restore local mode.
            // Verify the original targets, then repeat only the idempotent mode handoff.
            await VerifyAttachmentsAsync(attempt, new HashSet<string>(StringComparer.Ordinal), cancellationToken);
            await RequireOwnerAsync(attempt, cancellationToken);
            await cloudHandoff(cancellationToken);
            await RequireOwnerAsync(attempt, cancellationToken);
            return;
        }
        await transport.CheckRemainingCapacityAsync(attempt.Workspaces.Where(item => item.Receipt is null)
            .Select(item => payloads[item.OperationId]).ToArray(),
            attempt.Workspaces.SelectMany(item => item.Attachments)
                .Where(item => item.VerifiedCloudAttachmentId is null).ToArray(), cancellationToken);

        await SetPhaseAsync(attempt, CloudMigrationPhase.UploadingRecords, progress, cancellationToken);
        foreach (var workspace in attempt.Workspaces)
        {
            await RequireOwnerAsync(attempt, cancellationToken);
            if (workspace.Receipt is null)
            {
                var receipt = await transport.ImportAsync(new(workspace.OperationId, payloads[workspace.OperationId]), cancellationToken);
                ValidateReceipt(workspace, payloads[workspace.OperationId], receipt);
                workspace.Receipt = receipt;
                // Persist mappings before any attachment upload. An uncertain save is recovered through GET.
                await SaveAsync(attempt, cancellationToken);
            }
            progress?.Report(new(CloudMigrationPhase.UploadingRecords, "Uploading records", attempt.Workspaces.Count(item => item.Receipt is not null), attempt.Workspaces.Count));
        }

        await SetPhaseAsync(attempt, CloudMigrationPhase.UploadingAttachments, progress, cancellationToken);
        var verifiedThisRun = await TransferAttachmentsAsync(attempt, progress, cancellationToken);
        await SetPhaseAsync(attempt, CloudMigrationPhase.Verifying, progress, cancellationToken);
        await ReconcileReceiptsAsync(attempt, payloads, cancellationToken);
        await VerifyAttachmentsAsync(attempt, verifiedThisRun, cancellationToken);
        await SetPhaseAsync(attempt, CloudMigrationPhase.AwaitingCloudHandoff, progress, cancellationToken);
        await RequireOwnerAsync(attempt, cancellationToken);
        await cloudHandoff(cancellationToken);
        await RequireOwnerAsync(attempt, cancellationToken);
        attempt.Phase = CloudMigrationPhase.Completed;
        attempt.CompletedAt = DateTimeOffset.UtcNow;
        await SaveAsync(attempt, cancellationToken);
        progress?.Report(new(CloudMigrationPhase.Completed, "Cloud workspace ready", attempt.Workspaces.Count, attempt.Workspaces.Count));
    }

    private async Task<Dictionary<Guid, WorkspaceImportRequestDto>> ReadPreservedPayloadsAsync(CloudMigrationAttempt attempt, CancellationToken cancellationToken)
    {
        await store.VerifyFileAsync(attempt.AttemptId, attempt.DatabaseSnapshotFile, attempt.DatabaseSnapshotSha256, cancellationToken);
        var payloads = new Dictionary<Guid, WorkspaceImportRequestDto>();
        foreach (var workspace in attempt.Workspaces)
        {
            var bytes = await store.ReadVerifiedFileAsync(attempt.AttemptId, workspace.PayloadFile, workspace.PayloadSha256, cancellationToken);
            var payload = JsonSerializer.Deserialize<WorkspaceImportRequestDto>(bytes, JsonOptions)
                ?? throw new InvalidDataException("The preserved workspace could not be read.");
            if (payload.Workspace.Id != workspace.LocalWorkspaceId || payload.Attachments.Count != 0 || payload.AttachmentCount != workspace.Attachments.Count)
                throw new InvalidDataException("The preserved workspace and attachment manifest do not agree.");
            payloads.Add(workspace.OperationId, payload);
            foreach (var attachment in workspace.Attachments)
            {
                await store.VerifyFileAsync(attempt.AttemptId, attachment.File, attachment.Sha256, cancellationToken);
                if (new FileInfo(store.ResolveFile(attempt.AttemptId, attachment.File)).Length != attachment.SizeBytes)
                    throw new InvalidDataException("A preserved attachment has an unexpected size.");
            }
        }
        return payloads;
    }

    private async Task ReconcileReceiptsAsync(CloudMigrationAttempt attempt, IReadOnlyDictionary<Guid, WorkspaceImportRequestDto> payloads, CancellationToken cancellationToken)
    {
        foreach (var workspace in attempt.Workspaces)
        {
            await RequireOwnerAsync(attempt, cancellationToken);
            var receipt = await transport.FindReceiptAsync(workspace.OperationId, cancellationToken);
            if (receipt is null)
            {
                if (workspace.Receipt is not null)
                    throw new InvalidOperationException("A previously confirmed import is unavailable. Recovery stopped; no replacement will be created.");
                continue;
            }
            ValidateReceipt(workspace, payloads[workspace.OperationId], receipt);
            if (workspace.Receipt is not null && !CloudMigrationReceiptEquality.Equivalent(workspace.Receipt, receipt))
                throw new InvalidDataException("The server import receipt changed. Recovery requires review.");
            workspace.Receipt = receipt;
            await SaveAsync(attempt, cancellationToken);
        }
    }

    private async Task<HashSet<string>> TransferAttachmentsAsync(CloudMigrationAttempt attempt, IProgress<CloudMigrationProgress>? progress, CancellationToken cancellationToken)
    {
        var verifiedThisRun = new HashSet<string>(StringComparer.Ordinal);
        var total = attempt.Workspaces.Sum(item => item.Attachments.Count);
        var verifiedCount = attempt.Workspaces.Sum(item => item.Attachments.Count(file => file.VerifiedCloudAttachmentId is not null));
        foreach (var workspace in attempt.Workspaces)
        foreach (var attachment in workspace.Attachments)
        {
            await RequireOwnerAsync(attempt, cancellationToken);
            var result = workspace.Receipt!.Result;
            if (!result.Mappings.Tasks.TryGetValue(attachment.LocalTaskId, out var taskId))
                throw new InvalidDataException("An attachment has no confirmed task mapping. Recovery stopped without skipping it.");
            if (attachment.VerifiedCloudAttachmentId is null)
            {
                var attachmentId = await transport.UploadAndVerifyAttachmentAsync(result.Workspace.Id, taskId, attachment,
                    store.ResolveFile(attempt.AttemptId, attachment.File), cancellationToken);
                if (attachmentId <= 0) throw new InvalidDataException("An attachment upload did not return a valid identity.");
                attachment.VerifiedCloudAttachmentId = attachmentId;
                await SaveAsync(attempt, cancellationToken);
                verifiedThisRun.Add(attachment.ClientUploadId);
                verifiedCount++;
            }
            progress?.Report(new(CloudMigrationPhase.UploadingAttachments, "Uploading attachments",
                verifiedCount, total));
        }
        return verifiedThisRun;
    }

    private async Task VerifyAttachmentsAsync(CloudMigrationAttempt attempt, IReadOnlySet<string> verifiedThisRun, CancellationToken cancellationToken)
    {
        foreach (var workspace in attempt.Workspaces)
        foreach (var attachment in workspace.Attachments)
        {
            await RequireOwnerAsync(attempt, cancellationToken);
            // UploadAndVerify already hashed these downloads in this run. Persisted checkpoints from
            // earlier runs must still be reverified before handoff; this set is intentionally not durable.
            if (verifiedThisRun.Contains(attachment.ClientUploadId)) continue;
            await transport.VerifyAttachmentAsync(workspace.Receipt!.Result.Workspace.Id,
                workspace.Receipt.Result.Mappings.Tasks[attachment.LocalTaskId],
                attachment.VerifiedCloudAttachmentId ?? throw new InvalidDataException("A required attachment is not verified."),
                attachment.Sha256, attachment.SizeBytes, cancellationToken);
        }
    }

    private async Task RequireOwnerAsync(CloudMigrationAttempt attempt, CancellationToken cancellationToken) =>
        CloudMigrationAttemptStore.RequireBinding(attempt, await transport.GetBindingAsync(cancellationToken));

    private async Task SaveAsync(CloudMigrationAttempt attempt, CancellationToken cancellationToken) =>
        await store.SaveAsync(attempt, await transport.GetBindingAsync(cancellationToken), cancellationToken);

    private async Task SetPhaseAsync(CloudMigrationAttempt attempt, CloudMigrationPhase phase, IProgress<CloudMigrationProgress>? progress, CancellationToken cancellationToken)
    {
        attempt.Phase = phase;
        await SaveAsync(attempt, cancellationToken);
        progress?.Report(new(phase, phase switch
        {
            CloudMigrationPhase.UploadingRecords => "Uploading records",
            CloudMigrationPhase.UploadingAttachments => "Uploading attachments",
            CloudMigrationPhase.Verifying => "Verifying cloud records and attachments",
            _ => "Opening your cloud workspace"
        }, 0, 0));
    }

    private static void ValidateReceipt(CloudMigrationWorkspaceCheckpoint workspace, WorkspaceImportRequestDto payload, WorkspaceImportOperationResponseDto receipt)
    {
        if (receipt.OperationId != workspace.OperationId || receipt.RequestHash != WorkspaceImportRequestFingerprint.Compute(payload) ||
            receipt.Result?.Workspace?.Id is not > 0 || receipt.Result.Mappings is null || receipt.Result.Counts is null ||
            receipt.Result.Mappings.WorkspaceId != receipt.Result.Workspace.Id)
            throw new InvalidDataException("The server receipt does not match the preserved import.");
        var counts = receipt.Result.Counts;
        // Record imports deliberately omit file bytes; every preserved file is transferred separately.
        if (counts.Attachments != 0 || counts.AttachmentsSkipped != payload.AttachmentCount)
            throw new InvalidDataException("The server attachment counts do not match the preserved import. Local data is preserved.");
        var mappings = receipt.Result.Mappings;
        RequireMapping(payload.Boards.Select(item => item.Id), mappings.Boards, counts.Boards);
        RequireMapping(payload.Columns.Select(item => item.Id), mappings.Columns, counts.Columns);
        RequireMapping(payload.Tasks.Select(item => item.Id), mappings.Tasks, counts.Tasks);
        RequireMapping(payload.Steps.Select(item => item.Id), mappings.Steps, counts.Steps);
        RequireMapping(payload.ActivityEntries.Select(item => item.Id), mappings.ActivityEntries, counts.ActivityEntries);
        RequireMapping(payload.NoteVersions.Select(item => item.Id), mappings.NoteVersions, counts.NoteVersions);
        RequireMapping(payload.Dependencies.Select(item => item.Id), mappings.Dependencies, counts.Dependencies);
        RequireMapping(payload.Tags.Select(item => item.Id), mappings.Tags, counts.Tags);
        RequireMapping(payload.Lists.Select(item => item.Id), mappings.Lists, counts.Lists);
        RequireMapping(payload.ListItems.Select(item => item.Id), mappings.ListItems, counts.ListItems);
    }

    private static void RequireMapping(IEnumerable<int> ids, Dictionary<int, int>? mapping, int count)
    {
        var expected = ids.ToHashSet();
        if (mapping is null || count != expected.Count || !expected.SetEquals(mapping.Keys) ||
            mapping.Values.Any(id => id <= 0) || mapping.Values.Distinct().Count() != mapping.Count)
            throw new InvalidDataException("The imported record counts or mappings are incomplete. Local data is preserved.");
    }
}
