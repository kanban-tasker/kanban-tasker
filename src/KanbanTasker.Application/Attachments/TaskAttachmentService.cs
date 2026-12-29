using System.Security.Cryptography;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Application.Attachments;

public sealed class TaskAttachmentService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    ICurrentUserAccessor currentUserAccessor,
    IWorkspaceProvisioningService workspaceProvisioningService,
    IBillingFeatureGate billingFeatureGate,
    IAttachmentStorageUsageService storageUsageService,
    IAttachmentStorage attachmentStorage,
    IAttachmentBlobDeletionQueue blobDeletionQueue,
    IOptions<AttachmentOptions> options) : ITaskAttachmentService
{
    private const string CloudStorageProvider = "azure_blob";
    private const string PendingStatus = "pending";
    private const string ActiveStatus = "active";
    private const string FailedStatus = "failed";
    private const string CanceledStatus = "canceled";
    private const string DeletedStatus = "deleted";
    private const string ExpiredStatus = "expired";
    private const string SingleTransferMode = "single";
    private const string BlockTransferMode = "block";

    public async Task<IReadOnlyList<TaskAttachmentDto>> ListAsync(
        int workspaceId,
        int taskId,
        CancellationToken cancellationToken = default)
    {
        var session = await EnsureWorkspaceAccessAsync(workspaceId, cancellationToken);
        await EnsureTaskBelongsToWorkspaceAsync(workspaceId, taskId, cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var attachments = await db.Attachments.AsNoTracking()
            .Where(attachment =>
                attachment.WorkspaceId == session.WorkspaceId &&
                attachment.TaskId == taskId &&
                attachment.DeletedAt == null &&
                attachment.UploadStatus == ActiveStatus)
            .ToListAsync(cancellationToken);
        return attachments
            .OrderByDescending(attachment => attachment.CreatedAt)
            .ThenByDescending(attachment => attachment.Id)
            .Select(attachment => attachment.ToDto())
            .ToList();
    }

    public async Task<AttachmentUploadSessionDto> StartUploadAsync(
        int workspaceId,
        int taskId,
        CreateAttachmentUploadRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var session = await EnsureWorkspaceAccessAsync(workspaceId, cancellationToken);
        await EnsureTaskBelongsToWorkspaceAsync(workspaceId, taskId, cancellationToken);

        var normalizedFileName = NormalizeFileName(request.FileName);
        var contentType = NormalizeContentType(request.ContentType);
        var clientUploadId = NormalizeClientUploadId(request.ClientUploadId);
        ValidateFile(normalizedFileName, request.SizeBytes);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var mutation = await ProfileMutationLock.BeginAsync(db, session.UserProfileId, cancellationToken);
        await Account.AccountDeletionMutationAdmission.RequireActiveActorAsync(db, session.UserProfileId, cancellationToken);
        var databaseNow = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        if (!string.IsNullOrWhiteSpace(clientUploadId))
        {
            var existing = await db.Attachments
                .Where(attachment =>
                    attachment.WorkspaceId == workspaceId &&
                    attachment.TaskId == taskId &&
                    attachment.ClientUploadId == clientUploadId &&
                    attachment.UploadedByUserProfileId == session.UserProfileId &&
                    attachment.DeletedAt == null &&
                    (attachment.UploadStatus == ActiveStatus || attachment.UploadStatus == PendingStatus))
                .SingleOrDefaultAsync(cancellationToken);

            if (existing != null)
            {
                RequireSameUpload(existing, normalizedFileName, contentType, request.SizeBytes, request.Sha256);
                if (existing.UploadStatus == ActiveStatus)
                {
                    await mutation.CommitAsync(cancellationToken);
                    return new AttachmentUploadSessionDto
                    {
                        Attachment = existing.ToDto(),
                        ExpiresAt = DateTimeOffset.UtcNow,
                        TransferMode = GetTransferMode(existing.SizeBytes),
                        SingleUploadThresholdBytes = GetSingleUploadThresholdBytes(),
                        BlockSizeBytes = GetBlockUploadBlockSizeBytes(),
                        BlockUploadConcurrency = GetBlockUploadConcurrency(),
                        MaxFileSizeBytes = GetMaxFileSizeBytes()
                    };
                }

                if (existing.UploadExpiresAt is { } existingExpiry && existingExpiry > databaseNow)
                {
                    await mutation.CommitAsync(cancellationToken);
                    RequireConfiguredStorage();
                    var existingLink = await attachmentStorage.CreateSizedUploadLinkAsync(
                        existing.BlobName, existing.SizeBytes,
                        existing.ContentType,
                        existingExpiry,
                        cancellationToken);
                    return ToUploadSession(existing, existingLink);
                }
                // Never leave an expired pending row alongside a replacement with the same retry key.
                await MarkUploadFailedAndQueueBlobDeletionAsync(db, existing, ExpiredStatus, "upload_expired", cancellationToken);
                await mutation.CommitAsync(cancellationToken);
                throw new AttachmentOperationException("upload_expired", "The previous upload expired. Resume again to start a fresh verified transfer.");
            }
        }

        await storageUsageService.EnsureUploadAllowedAsync(
            session.UserProfileId,
            session.UserProfileId.ToString(),
            request.SizeBytes,
            cancellationToken);

        RequireConfiguredStorage();
        var installationQuota = options.Value.InstallationQuotaBytes;
        if (installationQuota > 0)
        {
            // Profile locks do not serialize two different users. Keep the shared gate until
            // the pending row commits. A retry of a reserved upload returned above.
            if (db.Database.IsNpgsql())
                await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(149731, 291)", cancellationToken);
            else if (db.Database.IsSqlServer())
                await db.Database.ExecuteSqlRawAsync(
                    "DECLARE @r int; EXEC @r = sp_getapplock @Resource = 'installation-attachments', @LockMode = 'Exclusive', @LockOwner = 'Transaction'; IF @r < 0 THROW 51000, 'Storage lock unavailable', 1;",
                    cancellationToken);
            else if (!db.Database.IsSqlite())
                throw new InvalidOperationException("No storage quota transaction policy for this database.");
            var allocated = await db.Attachments
                .Where(x => x.DeletedAt == null && (x.UploadStatus == ActiveStatus || x.UploadStatus == PendingStatus))
                .SumAsync(x => x.SizeBytes, cancellationToken);
            if (request.SizeBytes > installationQuota - allocated)
                throw new AttachmentOperationException("quota_exceeded", "This server has reached its attachment storage limit.");
        }
        var expiresAt = databaseNow.AddMinutes(Math.Max(1, options.Value.SasTtlMinutes));
        var entity = new DataAccess.Entities.TaskAttachmentEntity
        {
            WorkspaceId = workspaceId,
            TaskId = taskId,
            UploadedByUserProfileId = session.UserProfileId,
            FileName = normalizedFileName,
            OriginalFileName = normalizedFileName,
            ContentType = contentType,
            SizeBytes = request.SizeBytes,
            Sha256 = NormalizeSha256(request.Sha256),
            StorageProvider = CloudStorageProvider,
            BlobContainer = attachmentStorage.ContainerName,
            UploadStatus = PendingStatus,
            UploadExpiresAt = expiresAt,
            ClientUploadId = clientUploadId ?? string.Empty,
            CreatedAt = databaseNow
        };

        db.Attachments.Add(entity);
        await db.SaveChangesAsync(cancellationToken);

        entity.BlobName = BuildBlobName(workspaceId);
        await db.SaveChangesAsync(cancellationToken);

        await mutation.CommitAsync(cancellationToken);
        // Reserve once before external I/O. If signing fails or its response is lost, retain
        // the pending retry key until expiry; another retry may already be uploading it.
        var link = await attachmentStorage.CreateSizedUploadLinkAsync(entity.BlobName, entity.SizeBytes, contentType, expiresAt, cancellationToken);
        return ToUploadSession(entity, link);
    }

    public async Task<TaskAttachmentDto> CompleteUploadAsync(
        int workspaceId,
        int taskId,
        int attachmentId,
        CompleteAttachmentUploadRequestDto request,
        CancellationToken cancellationToken = default)
    {
        await EnsureWorkspaceAccessAsync(workspaceId, cancellationToken);
        await EnsureTaskBelongsToWorkspaceAsync(workspaceId, taskId, cancellationToken);
        var snapshot = await ReadCompletionSnapshotAsync(workspaceId, taskId, attachmentId, request, cancellationToken);
        if (snapshot.UploadStatus == ActiveStatus) return snapshot.ToDto();

        // Storage reads and hashing can take time. Never hold the account quota lock across
        // them; finalize only after reloading and validating the still-pending upload.
        var verification = await VerifyPendingBlobAsync(snapshot, request, cancellationToken);
        await EnsureWorkspaceAccessAsync(workspaceId, cancellationToken);
        await EnsureTaskBelongsToWorkspaceAsync(workspaceId, taskId, cancellationToken);
        return await FinalizeVerifiedUploadAsync(snapshot, request, verification, cancellationToken);
    }

    private async Task<DataAccess.Entities.TaskAttachmentEntity> ReadCompletionSnapshotAsync(int workspaceId, int taskId,
        int attachmentId, CompleteAttachmentUploadRequestDto request, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var mutation = await AttachmentMutationLock.BeginAsync(db, workspaceId, attachmentId, cancellationToken);
        var attachment = await FindCompletionTargetAsync(db, workspaceId, taskId, attachmentId, cancellationToken);
        var failure = await ValidateCompletionStateAsync(db, attachment, request, cancellationToken);
        await mutation.CommitAsync(cancellationToken);
        if (failure is not null) throw failure;
        return attachment;
    }

    private static async Task<DataAccess.Entities.TaskAttachmentEntity> FindCompletionTargetAsync(KanbanDbContext db,
        int workspaceId, int taskId, int attachmentId, CancellationToken cancellationToken) =>
        await db.Attachments.SingleOrDefaultAsync(item => item.WorkspaceId == workspaceId && item.TaskId == taskId
            && item.Id == attachmentId && item.DeletedAt == null, cancellationToken)
        ?? throw new AttachmentOperationException("not_found", "Attachment not found.");

    private async Task<AttachmentOperationException?> ValidateCompletionStateAsync(KanbanDbContext db,
        DataAccess.Entities.TaskAttachmentEntity attachment, CompleteAttachmentUploadRequestDto request, CancellationToken cancellationToken)
    {
        RequireMatchingCompletion(attachment, request);
        if (attachment.UploadStatus == ActiveStatus) return null;
        if (attachment.UploadStatus != PendingStatus)
            throw new AttachmentOperationException("upload_not_pending", "This attachment upload is not pending.");
        if (attachment.UploadExpiresAt is not { } expiry ||
            expiry.UtcDateTime > await DatabaseClock.GetUtcNowAsync(db, cancellationToken)) return null;
        await MarkUploadFailedAndQueueBlobDeletionAsync(db, attachment, ExpiredStatus, "upload_expired", cancellationToken);
        return new AttachmentOperationException("upload_expired", "This attachment upload session has expired.");
    }

    private sealed record UploadBlobVerification(AttachmentStorageProperties Properties, string Sha256, AttachmentOperationException? Failure = null);

    private async Task<UploadBlobVerification> VerifyPendingBlobAsync(DataAccess.Entities.TaskAttachmentEntity attachment,
        CompleteAttachmentUploadRequestDto request, CancellationToken cancellationToken)
    {
        try
        {
            var properties = await attachmentStorage.GetPropertiesAsync(attachment.BlobName, cancellationToken);
            if (properties.SizeBytes != attachment.SizeBytes)
                return new(properties, string.Empty, new("blob_size_mismatch", "The uploaded attachment size did not match the expected size."));
            var computed = await ComputeBlobSha256Async(attachment.BlobName, cancellationToken);
            var expected = NormalizeSha256(request.Sha256);
            if (string.IsNullOrWhiteSpace(expected)) expected = attachment.Sha256;
            var mismatch = !string.IsNullOrWhiteSpace(expected) && !expected.Equals(computed, StringComparison.OrdinalIgnoreCase);
            return new(properties, computed, mismatch ? new("sha256_mismatch", "The uploaded attachment checksum did not match the expected checksum.") : null);
        }
        catch (AttachmentStorageNotFoundException)
        {
            throw new AttachmentOperationException("blob_not_found", "The uploaded attachment file was not found.");
        }
    }

    private async Task<TaskAttachmentDto> FinalizeVerifiedUploadAsync(DataAccess.Entities.TaskAttachmentEntity snapshot,
        CompleteAttachmentUploadRequestDto request, UploadBlobVerification verification, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var mutation = await AttachmentMutationLock.BeginAsync(db, snapshot.WorkspaceId, snapshot.Id, cancellationToken);
        var attachment = await FindCompletionTargetAsync(db, snapshot.WorkspaceId, snapshot.TaskId, snapshot.Id, cancellationToken);
        var failure = await ValidateCompletionStateAsync(db, attachment, request, cancellationToken);
        if (failure is not null || attachment.UploadStatus == ActiveStatus)
        {
            await mutation.CommitAsync(cancellationToken);
            if (failure is not null) throw failure;
            return attachment.ToDto();
        }
        RequireUnchangedPendingUpload(snapshot, attachment);
        if (verification.Failure is { } rejected)
        {
            await MarkUploadFailedAndQueueBlobDeletionAsync(db, attachment, FailedStatus, rejected.Code, cancellationToken);
            await mutation.CommitAsync(cancellationToken);
            throw rejected;
        }
        attachment.ContentType = NormalizeContentType(verification.Properties.ContentType);
        attachment.StorageETag = string.IsNullOrWhiteSpace(request.ETag) ? verification.Properties.ETag : request.ETag.Trim();
        attachment.Sha256 = verification.Sha256;
        attachment.CompletedAt = DateTimeOffset.UtcNow;
        attachment.UploadStatus = ActiveStatus;
        attachment.UploadFailureReasonCode = string.Empty;
        await db.SaveChangesAsync(cancellationToken);
        await mutation.CommitAsync(cancellationToken);
        return attachment.ToDto();
    }

    private static void RequireUnchangedPendingUpload(DataAccess.Entities.TaskAttachmentEntity before, DataAccess.Entities.TaskAttachmentEntity after)
    {
        if (before.BlobName != after.BlobName || before.SizeBytes != after.SizeBytes || before.Sha256 != after.Sha256
            || before.UploadExpiresAt != after.UploadExpiresAt || before.UploadedByUserProfileId != after.UploadedByUserProfileId
            || before.ClientUploadId != after.ClientUploadId)
            throw new AttachmentOperationException("upload_payload_conflict", "The pending upload changed during verification. Retry its current state.");
    }

    public async Task CancelUploadAsync(
        int workspaceId,
        int taskId,
        int attachmentId,
        CancellationToken cancellationToken = default)
    {
        var session = await EnsureWorkspaceAccessAsync(workspaceId, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var mutation = await AttachmentMutationLock.BeginAsync(db, workspaceId, attachmentId, cancellationToken);
        var attachment = await db.Attachments
            .Where(item =>
                item.WorkspaceId == workspaceId &&
                item.TaskId == taskId &&
                item.Id == attachmentId &&
                item.DeletedAt == null &&
                item.UploadStatus == PendingStatus)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new AttachmentOperationException("not_found", "Pending attachment upload not found.");

        await MarkUploadFailedAndQueueBlobDeletionAsync(db, attachment, CanceledStatus, "upload_canceled", cancellationToken);
        await mutation.CommitAsync(cancellationToken);
    }

    public async Task<AttachmentDownloadLinkDto> CreateDownloadLinkAsync(
        int workspaceId,
        int taskId,
        int attachmentId,
        CancellationToken cancellationToken = default)
    {
        await EnsureWorkspaceAccessAsync(workspaceId, cancellationToken);
        var attachment = await GetActiveAttachmentAsync(workspaceId, taskId, attachmentId, cancellationToken);
        return await CreateDownloadLinkForAttachmentAsync(attachment, cancellationToken);
    }

    public async Task<AttachmentDownloadLinkDto> CreateOffboardingDownloadLinkAsync(
        int attachmentId,
        CancellationToken cancellationToken = default)
    {
        var attachment = await GetOffboardingAttachmentAsync(attachmentId, cancellationToken);
        return await CreateDownloadLinkForAttachmentAsync(attachment, cancellationToken);
    }

    public async Task<int> CleanupExpiredUploadsAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        var expired = await AttachmentUploadQueries.Expired(db).AsNoTracking()
            .OrderBy(attachment => attachment.Id)
            .Select(attachment => new { attachment.Id, attachment.WorkspaceId })
            .Take(100).ToListAsync(cancellationToken);
        var cleaned = 0;

        foreach (var attachment in expired)
        {
            await using var mutation = await AttachmentMutationLock.BeginAsync(db, attachment.WorkspaceId, attachment.Id, cancellationToken);
            var current = await AttachmentUploadQueries.Expired(db)
                .SingleOrDefaultAsync(item => item.Id == attachment.Id, cancellationToken);
            if (current is not null)
            {
                await MarkUploadFailedAndQueueBlobDeletionAsync(db, current, ExpiredStatus, "upload_expired", cancellationToken);
                cleaned++;
            }
            await mutation.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
        }
        return cleaned;
    }

    public async Task DeleteAsync(
        int workspaceId,
        int taskId,
        int attachmentId,
        CancellationToken cancellationToken = default)
    {
        await EnsureWorkspaceAccessAsync(workspaceId, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var mutation = await AttachmentMutationLock.BeginAsync(db, workspaceId, attachmentId, cancellationToken);
        var attachment = await db.Attachments
            .Where(item =>
                item.WorkspaceId == workspaceId &&
                item.TaskId == taskId &&
                item.Id == attachmentId &&
                item.DeletedAt == null &&
                item.UploadStatus == ActiveStatus)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new AttachmentOperationException("not_found", "Attachment not found.");

        await SoftDeleteAttachmentAsync(attachment, cancellationToken, db);
        await mutation.CommitAsync(cancellationToken);
    }

    public async Task DeleteByIdAsync(
        int workspaceId,
        int attachmentId,
        CancellationToken cancellationToken = default)
    {
        await EnsureWorkspaceAccessAsync(workspaceId, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var mutation = await AttachmentMutationLock.BeginAsync(db, workspaceId, attachmentId, cancellationToken);
        var attachment = await db.Attachments
            .Where(item =>
                item.WorkspaceId == workspaceId &&
                item.Id == attachmentId &&
                item.DeletedAt == null &&
                item.UploadStatus == ActiveStatus)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new AttachmentOperationException("not_found", "Attachment not found.");

        await SoftDeleteAttachmentAsync(attachment, cancellationToken, db);
        await mutation.CommitAsync(cancellationToken);
    }

    private async Task<WorkspaceSession> EnsureWorkspaceAccessAsync(int workspaceId, CancellationToken cancellationToken)
    {
        var session = await workspaceProvisioningService.GetWorkspaceAsync(workspaceId, cancellationToken);
        await billingFeatureGate.EnsureWorkspaceAccessAllowedAsync(session.UserProfileId.ToString(), cancellationToken);
        return session;
    }

    private async Task EnsureTaskBelongsToWorkspaceAsync(
        int workspaceId,
        int taskId,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var exists = await db.Tasks.AsNoTracking()
            .AnyAsync(task =>
                task.Id == taskId &&
                task.Board != null &&
                task.Board.WorkspaceId == workspaceId,
                cancellationToken);
        if (!exists)
        {
            throw new AttachmentOperationException("not_found", "Task not found.");
        }
    }

    private async Task<DataAccess.Entities.TaskAttachmentEntity> GetActiveAttachmentAsync(
        int workspaceId,
        int taskId,
        int attachmentId,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var attachment = await db.Attachments.AsNoTracking()
            .Where(item =>
                item.WorkspaceId == workspaceId &&
                item.TaskId == taskId &&
                item.Id == attachmentId &&
                item.DeletedAt == null &&
                item.UploadStatus == ActiveStatus)
            .SingleOrDefaultAsync(cancellationToken);
        if (attachment == null)
        {
            throw new AttachmentOperationException("not_found", "Attachment not found.");
        }

        return attachment;
    }

    private async Task SoftDeleteAttachmentAsync(
        DataAccess.Entities.TaskAttachmentEntity attachment,
        CancellationToken cancellationToken,
        KanbanDbContext? existingDb = null)
    {
        var ownsDb = existingDb == null;
        var db = existingDb ?? await dbContextFactory.CreateDbContextAsync(cancellationToken);
        try
        {
            if (existingDb == null)
            {
                db.Attachments.Attach(attachment);
            }

            attachment.DeletedAt = DateTimeOffset.UtcNow;
            attachment.UploadStatus = DeletedStatus;
            await blobDeletionQueue.EnqueueAsync(
                db,
                attachment.BlobName,
                attachment.Id,
                "attachment_deleted",
                cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            if (ownsDb)
            {
                await db.DisposeAsync();
            }
        }

    }

    private void ValidateFile(string fileName, long sizeBytes)
    {
        if (sizeBytes < 0 || sizeBytes > GetMaxFileSizeBytes())
        {
            throw new AttachmentOperationException("file_too_large", "The attachment is larger than the allowed size.");
        }

        var extension = Path.GetExtension(fileName);
        if (!string.IsNullOrWhiteSpace(extension) &&
            options.Value.BlockedExtensions.Any(blocked => string.Equals(blocked, extension, StringComparison.OrdinalIgnoreCase)))
        {
            throw new AttachmentOperationException("blocked_file_type", "This file type is not allowed for attachments.");
        }
    }

    private static string NormalizeFileName(string fileName)
    {
        fileName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return "attachment";
        }

        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            fileName = fileName.Replace(invalid, '_');
        }

        return fileName.Length > 260 ? fileName[..260] : fileName;
    }

    private static string NormalizeContentType(string contentType) =>
        string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType.Trim();

    private static string BuildBlobName(int workspaceId) =>
        $"workspaces/{workspaceId}/attachments/{Guid.NewGuid():N}";

    private static string NormalizeSha256(string? sha256)
    {
        if (string.IsNullOrWhiteSpace(sha256))
        {
            return string.Empty;
        }

        sha256 = sha256.Trim().ToLowerInvariant();
        return sha256.Length > 128 ? sha256[..128] : sha256;
    }

    private AttachmentUploadSessionDto ToUploadSession(
        DataAccess.Entities.TaskAttachmentEntity attachment,
        AttachmentStorageLink link) => new()
        {
            Attachment = attachment.ToDto(),
            UploadUrl = link.Uri.ToString(),
            ExpiresAt = link.ExpiresAt,
            RequiredHeaders = link.RequiredHeaders.ToDictionary(),
            TransferMode = GetTransferMode(attachment.SizeBytes),
            SingleUploadThresholdBytes = GetSingleUploadThresholdBytes(),
            BlockSizeBytes = GetBlockUploadBlockSizeBytes(),
            BlockUploadConcurrency = GetBlockUploadConcurrency(),
            MaxFileSizeBytes = GetMaxFileSizeBytes()
        };

    private string GetTransferMode(long sizeBytes) =>
        sizeBytes <= GetSingleUploadThresholdBytes() ? SingleTransferMode : BlockTransferMode;

    private long GetMaxFileSizeBytes() =>
        options.Value.MaxFileSizeBytes > 0 ? options.Value.MaxFileSizeBytes : 150L * 1024 * 1024;

    private long GetSingleUploadThresholdBytes()
    {
        var threshold = options.Value.SingleUploadThresholdBytes;
        if (threshold <= 0)
        {
            threshold = 16L * 1024 * 1024;
        }

        return Math.Min(threshold, GetMaxFileSizeBytes());
    }

    private int GetBlockUploadBlockSizeBytes() =>
        options.Value.BlockUploadBlockSizeBytes > 0 ? options.Value.BlockUploadBlockSizeBytes : 8 * 1024 * 1024;

    private int GetBlockUploadConcurrency() =>
        Math.Clamp(options.Value.BlockUploadConcurrency <= 0 ? 2 : options.Value.BlockUploadConcurrency, 1, 4);

    private async Task MarkUploadFailedAndQueueBlobDeletionAsync(
        KanbanDbContext db,
        DataAccess.Entities.TaskAttachmentEntity attachment,
        string status,
        string reasonCode,
        CancellationToken cancellationToken)
    {
        attachment.UploadStatus = status;
        attachment.UploadFailureReasonCode = reasonCode;
        attachment.DeletedAt = DateTimeOffset.UtcNow;
        await blobDeletionQueue.EnqueueAsync(
            db,
            attachment.BlobName,
            attachment.Id,
            reasonCode,
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<AttachmentDownloadLinkDto> CreateDownloadLinkForAttachmentAsync(
        DataAccess.Entities.TaskAttachmentEntity attachment,
        CancellationToken cancellationToken)
    {
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(Math.Max(1, options.Value.SasTtlMinutes));
        var link = await attachmentStorage.CreateDownloadLinkAsync(attachment.BlobName, expiresAt, cancellationToken);
        return new AttachmentDownloadLinkDto
        {
            DownloadUrl = link.Uri.ToString(),
            ExpiresAt = link.ExpiresAt,
            FileName = attachment.FileName,
            ContentType = attachment.ContentType,
            SizeBytes = attachment.SizeBytes
        };
    }

    private async Task<DataAccess.Entities.TaskAttachmentEntity> GetOffboardingAttachmentAsync(
        int attachmentId,
        CancellationToken cancellationToken)
    {
        var user = currentUserAccessor.GetCurrentUser();
        if (user.UserProfileId is null)
        {
            throw new UnauthorizedAccessException("A Kanban cloud session is required.");
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Attachments.AsNoTracking()
            .Where(item =>
                item.Id == attachmentId &&
                item.DeletedAt == null &&
                item.UploadStatus == ActiveStatus &&
                item.Task != null &&
                item.Task.Board != null &&
                item.Task.Board.Workspace != null &&
                item.Task.Board.Workspace.Members.Any(member => member.UserProfileId == user.UserProfileId))
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new AttachmentOperationException("not_found", "Attachment not found.");
    }

    private void RequireConfiguredStorage()
    {
        if (!attachmentStorage.IsConfigured)
            throw new AttachmentOperationException("attachment_storage_unavailable", "Attachment storage is currently unavailable.");
    }

    private static void RequireSameUpload(DataAccess.Entities.TaskAttachmentEntity attachment, string fileName, string contentType, long sizeBytes, string? sha256)
    {
        if (attachment.FileName != fileName || !attachment.ContentType.Equals(contentType, StringComparison.OrdinalIgnoreCase) || attachment.SizeBytes != sizeBytes)
            throw new AttachmentOperationException("upload_payload_conflict", "This upload identity is already bound to a different file.");
        RequireMatchingCompletion(attachment, new() { SizeBytes = sizeBytes, Sha256 = sha256 ?? string.Empty });
    }

    private static void RequireMatchingCompletion(DataAccess.Entities.TaskAttachmentEntity attachment, CompleteAttachmentUploadRequestDto request)
    {
        var hash = NormalizeSha256(request.Sha256);
        if (request.SizeBytes is { } size && attachment.SizeBytes != size ||
            !string.IsNullOrWhiteSpace(hash) && !string.IsNullOrWhiteSpace(attachment.Sha256) && !hash.Equals(attachment.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new AttachmentOperationException("upload_payload_conflict", "This upload identity is already bound to a different file.");
    }

    private static string? NormalizeClientUploadId(string? clientUploadId)
    {
        if (string.IsNullOrWhiteSpace(clientUploadId))
        {
            return null;
        }

        clientUploadId = clientUploadId.Trim();
        return clientUploadId.Length > 200 ? clientUploadId[..200] : clientUploadId;
    }

    private async Task<string> ComputeBlobSha256Async(
        string blobName,
        CancellationToken cancellationToken)
    {
        var download = await attachmentStorage.OpenReadAsync(blobName, cancellationToken);
        await using var content = download.Content;
        using var sha256 = SHA256.Create();
        var buffer = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
        {
            sha256.TransformBlock(buffer, 0, read, null, 0);
        }

        sha256.TransformFinalBlock([], 0, 0);
        return Convert.ToHexString(sha256.Hash!).ToLowerInvariant();
    }
}
