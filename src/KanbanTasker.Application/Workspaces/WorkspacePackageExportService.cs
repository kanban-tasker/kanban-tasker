using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Account;
using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Workers;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Application.Workspaces;

public sealed partial class WorkspacePackageExportService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    ICurrentUserAccessor currentUserAccessor,
    IWorkspaceOwnerAuthorizationService ownerAuthorization,
    IAttachmentStorage attachmentStorage,
    IAttachmentBlobDeletionQueue deletionQueue,
    IOptions<WorkspaceLifecycleOptions> options,
    TimeProvider timeProvider,
    ILogger<WorkspacePackageExportService> logger,
    IWorkspaceExportAttemptRepository attempts,
    WorkspaceExportArtifactPublisher artifactPublisher,
    IWorkerShutdown? shutdown = null) : IWorkspacePackageExportService
{
    private readonly SemaphoreSlim processingGate = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    public async Task<WorkspaceExportJobDto> CreateAsync(int workspaceId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var authorization = await ownerAuthorization.AuthorizeAsync(db, workspaceId, includeArchived: true, cancellationToken);
        EnsureStorageAvailable();
        await using var transaction = await ProfileMutationLock.BeginAsync(db, authorization.UserProfileId, cancellationToken);
        await AccountDeletionMutationAdmission.RequireActiveActorAsync(db, authorization.UserProfileId, cancellationToken);
        await ownerAuthorization.AuthorizeAsync(db, workspaceId, includeArchived: true, cancellationToken);
        var workspace = await db.Workspaces.AsNoTracking()
            .SingleAsync(item => item.Id == workspaceId, cancellationToken);
        if (workspace.DeletionToken is not null)
        {
            throw new WorkspaceException(WorkspaceException.DeletionInProgress, "Workspace deletion is in progress.");
        }

        var existingJobs = await db.WorkspaceExportJobs.AsNoTracking()
            .Where(job => job.WorkspaceId == workspaceId &&
                          job.RequestedByUserProfileId == authorization.UserProfileId &&
                          (job.Status == WorkspaceExportStatuses.Queued || job.Status == WorkspaceExportStatuses.Processing))
            .ToListAsync(cancellationToken);
        var existing = existingJobs.MaxBy(job => job.CreatedAt);
        if (existing is not null)
        {
            return ToDto(existing);
        }

        var now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        var job = new WorkspaceExportJobEntity
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            RequestedByUserProfileId = authorization.UserProfileId,
            Status = WorkspaceExportStatuses.Queued,
            NextAttemptAt = now,
            CreatedAt = now,
            UpdatedAt = now,
            ExpiresAt = now.AddHours(Math.Clamp(options.Value.ExportRetentionHours, 1, 168))
        };
        db.WorkspaceExportJobs.Add(job);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ToDto(job);
    }

    public async Task<WorkspaceExportJobDto> GetAsync(Guid exportId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var userProfileId = await ResolveCurrentUserProfileIdAsync(db, cancellationToken) ?? throw NotFound();
        var job = await db.WorkspaceExportJobs.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == exportId && item.RequestedByUserProfileId == userProfileId, cancellationToken)
            ?? throw NotFound();
        return ToDto(job);
    }

    public async Task<WorkspaceExportDownloadLinkDto> CreateDownloadLinkAsync(
        Guid exportId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var userProfileId = await ResolveCurrentUserProfileIdAsync(db, cancellationToken) ?? throw NotFound();
        var job = await db.WorkspaceExportJobs.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == exportId && item.RequestedByUserProfileId == userProfileId, cancellationToken)
            ?? throw NotFound();
        EnsureStorageAvailable();
        var now = timeProvider.GetUtcNow();
        if (job.Status != WorkspaceExportStatuses.Completed || job.ExpiresAt <= now || string.IsNullOrWhiteSpace(job.BlobName))
        {
            throw new WorkspaceException(WorkspaceException.ExportNotReady, "Workspace export is not ready for download.");
        }

        var expiresAt = now.AddMinutes(Math.Clamp(options.Value.ExportDownloadSasMinutes, 1, 60));
        var link = await attachmentStorage.CreateDownloadLinkAsync(job.BlobName, expiresAt, cancellationToken);
        return new WorkspaceExportDownloadLinkDto
        {
            Url = link.Uri,
            ExpiresAt = link.ExpiresAt,
            FileName = $"kanban-workspace-{job.Id:N}.zip"
        };
    }

    public async Task CancelAsync(Guid exportId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var userProfileId = await ResolveCurrentUserProfileIdAsync(db, cancellationToken) ?? throw NotFound();
        var job = await db.WorkspaceExportJobs.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == exportId && item.RequestedByUserProfileId == userProfileId, cancellationToken)
            ?? throw NotFound();
        if (job.Status is WorkspaceExportStatuses.Completed or WorkspaceExportStatuses.Failed or WorkspaceExportStatuses.Expired)
        {
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await WorkspaceExportTransitions.CancelAsync(db, exportId, userProfileId, cancellationToken)) return;
        job = await db.WorkspaceExportJobs.AsNoTracking().SingleAsync(item => item.Id == exportId, cancellationToken);
        if (!string.IsNullOrWhiteSpace(job.BlobName))
        {
            await deletionQueue.EnqueueAsync(db, job.BlobName, null, "workspace_export_canceled", cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<int> ProcessDueAsync(string workerId, CancellationToken cancellationToken = default)
    {
        if (!attachmentStorage.IsConfigured || !artifactPublisher.IsConfigured)
        {
            return 0;
        }

        if (!await processingGate.WaitAsync(0, cancellationToken)) return 0;
        try
        {
            return await ProcessBatchAsync(cancellationToken);
        }
        finally
        {
            processingGate.Release();
        }
    }

    private async Task<int> ProcessBatchAsync(CancellationToken cancellationToken)
    {
        using var claims = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown?.StoppingToken ?? default);
        var batchSize = Math.Clamp(options.Value.ExportBatchSize, 1, 25);
        var leaseSeconds = Math.Clamp(options.Value.ExportLockMinutes, 1, 60) * 60;
        var candidates = await attempts.FindDueAsync(batchSize, claims.Token);

        var processed = 0;
        foreach (var id in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (claims.IsCancellationRequested) break;
            var job = await attempts.TryClaimAsync(id, leaseSeconds, claims.Token);
            if (job is null)
            {
                continue;
            }

            await ProcessWithOwnershipAsync(job, leaseSeconds, cancellationToken);
            processed++;
        }

        return processed;
    }

    public async Task<int> CleanupExpiredAsync(CancellationToken cancellationToken = default)
    {
        var batchSize = Math.Clamp(options.Value.CleanupBatchSize, 1, 500);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        var jobs = await GetExpiredExportsAsync(db, now, batchSize, cancellationToken);
        var expired = 0;
        foreach (var job in jobs)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            if (!await WorkspaceExportTransitions.ExpireAsync(db, job.Id, cancellationToken)) continue;
            var current = await db.WorkspaceExportJobs.AsNoTracking().SingleAsync(item => item.Id == job.Id, cancellationToken);
            if (!string.IsNullOrWhiteSpace(current.BlobName))
            {
                await deletionQueue.EnqueueAsync(db, current.BlobName, null, "workspace_export_expired", cancellationToken);
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            expired++;
        }

        return expired;
    }

    private static async Task<List<WorkspaceExportJobEntity>> GetExpiredExportsAsync(
        KanbanDbContext db,
        DateTimeOffset now,
        int batchSize,
        CancellationToken cancellationToken)
    {
        if (db.Database.IsSqlite())
        {
            return await db.WorkspaceExportJobs
                .FromSqlInterpolated($"""
                    SELECT *
                    FROM "WorkspaceExportJobs"
                    WHERE julianday("ExpiresAt") <= julianday({now})
                      AND "Status" <> {WorkspaceExportStatuses.Expired}
                    ORDER BY julianday("ExpiresAt"), "Id"
                    LIMIT {batchSize}
                    """)
                .AsNoTracking()
                .ToListAsync(cancellationToken);
        }

        return await db.WorkspaceExportJobs.AsNoTracking()
            .Where(job => job.ExpiresAt <= now && job.Status != WorkspaceExportStatuses.Expired)
            .OrderBy(job => job.ExpiresAt)
            .ThenBy(job => job.Id)
            .Take(batchSize)
            .ToListAsync(cancellationToken);
    }

    private async Task ProcessClaimedAsync(WorkspaceExportJobEntity job, CancellationToken cancellationToken)
    {
        var exportId = job.Id;
        var attemptToken = job.LockedBy;
        var tempPath = Path.Combine(Path.GetTempPath(), $"kanban-workspace-export-{Guid.NewGuid():N}.zip");
        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            if (job.WorkspaceId is not { } workspaceId)
            {
                await MarkFailedAsync(job, "workspace_not_found", "The source workspace is no longer available.", cancellationToken);
                return;
            }

            var workspace = await db.Workspaces.AsNoTracking().SingleOrDefaultAsync(item => item.Id == workspaceId, cancellationToken);
            var isOwner = workspace is not null && await db.WorkspaceMembers.AsNoTracking().AnyAsync(
                member => member.WorkspaceId == workspaceId && member.UserProfileId == job.RequestedByUserProfileId && member.Role == "Owner",
                cancellationToken);
            if (workspace is null || !isOwner)
            {
                await MarkFailedAsync(job, "workspace_not_found", "The source workspace is no longer available.", cancellationToken);
                return;
            }

            var manifest = await WorkspaceExportService.ExportWorkspaceAsync(db, workspace, cancellationToken);
            await BuildPackageAsync(db, manifest, tempPath, cancellationToken);
            await using var package = File.OpenRead(tempPath);
            await artifactPublisher.PublishAsync(exportId, attemptToken, package,
                Math.Clamp(options.Value.ExportRetentionHours, 1, 168), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Workspace export job failed. ExportId={WorkspaceExportId}; ErrorType={ErrorType}", exportId, ex.GetType().Name);
            await RetryOrFailAsync(job, ex, cancellationToken);
        }
        finally
        {
            try { File.Delete(tempPath); } catch { }
        }
    }

    private async Task BuildPackageAsync(
        KanbanDbContext db,
        WorkspaceImportRequestDto manifest,
        string tempPath,
        CancellationToken cancellationToken)
    {
        await using var file = new FileStream(tempPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, true);
        using var bounded = new ExportPackageWriteStream(file, WorkspaceLifecycleOptions.MaximumExportPackageBytes);
        using var archive = new ZipArchive(bounded, ZipArchiveMode.Create, leaveOpen: true);
        var manifestEntry = archive.CreateEntry("workspace.json", CompressionLevel.Optimal);
        await using (var manifestStream = await manifestEntry.OpenAsync(cancellationToken))
        {
            await JsonSerializer.SerializeAsync(manifestStream, manifest, JsonOptions, cancellationToken);
        }

        await WorkspacePackageContents.WriteGuideAndTablesAsync(archive, manifest, cancellationToken);
        var attachmentFiles = manifest.Attachments.ToDictionary(attachment => attachment.Id);
        var attachmentIds = attachmentFiles.Keys.ToList();
        var attachments = await db.Attachments.AsNoTracking()
            .Where(db.Database.IsSqlite()
                ? attachment => EF.Parameter(attachmentIds).Contains(attachment.Id)
                : attachment => attachmentIds.Contains(attachment.Id))
            .OrderBy(attachment => attachment.Id)
            .ToListAsync(cancellationToken);
        if (attachments.Count != attachmentIds.Count)
        {
            throw new InvalidDataException("An active attachment changed while the workspace export was being prepared.");
        }

        foreach (var attachment in attachments)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(attachment.BlobName))
            {
                throw new InvalidDataException($"Attachment {attachment.Id} does not have an active blob.");
            }

            var download = await attachmentStorage.OpenReadAsync(attachment.BlobName, cancellationToken);
            await using var input = download.Content;
            var entry = archive.CreateEntry(WorkspacePackageContents.AttachmentPath(attachmentFiles[attachment.Id]), CompressionLevel.Optimal);
            await using var output = await entry.OpenAsync(cancellationToken);
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long copied = 0;
            while (true)
            {
                var read = await input.ReadAsync(buffer, cancellationToken);
                if (read == 0) break;
                copied += read;
                hasher.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }

            var hash = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
            if (copied != attachment.SizeBytes || !string.Equals(hash, attachment.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Attachment {attachment.Id} failed export integrity validation.");
            }
        }
    }

    private async Task RetryOrFailAsync(WorkspaceExportJobEntity job, Exception ex, CancellationToken cancellationToken)
    {
        if (ex is WorkspaceExportSizeLimitException)
        {
            await MarkFailedAsync(job, "workspace_export_size_limit", "The export package exceeds the 190 GiB limit.", cancellationToken);
            return;
        }
        var count = job.AttemptCount + 1;
        var terminal = count >= Math.Clamp(options.Value.ExportMaxAttempts, 1, 10);
        var retrySeconds = (int)TimeSpan.FromMinutes(Math.Min(Math.Pow(2, Math.Min(count, 10)), 30)).TotalSeconds;
        var code = ex is InvalidDataException ? "workspace_export_integrity_failed" : "workspace_export_failed";
        var message = ex is InvalidDataException
            ? "An attachment changed or failed integrity validation while the export was prepared."
            : "The workspace export could not be completed. Try again.";
        await attempts.FailAsync(job.Id, job.LockedBy,
            new WorkspaceExportFailure(count, terminal, retrySeconds, code, message), cancellationToken);
    }

    private Task<bool> MarkFailedAsync(WorkspaceExportJobEntity job, string code, string message, CancellationToken cancellationToken) =>
        attempts.FailAsync(job.Id, job.LockedBy,
            new WorkspaceExportFailure(job.AttemptCount, true, 0, code, message), cancellationToken);

    private async Task<int?> ResolveCurrentUserProfileIdAsync(KanbanDbContext db, CancellationToken cancellationToken)
    {
        var currentUser = currentUserAccessor.GetCurrentUser();
        return currentUser.UserProfileId ?? await db.UserProfiles.AsNoTracking()
            .Where(user => user.Provider == currentUser.Provider && user.SubjectId == currentUser.SubjectId)
            .Select(user => (int?)user.Id)
            .SingleOrDefaultAsync(cancellationToken);
    }

    private void EnsureStorageAvailable()
    {
        if (!attachmentStorage.IsConfigured || !artifactPublisher.IsConfigured)
        {
            throw new WorkspaceException(WorkspaceException.ExportUnavailable, "Workspace exports are temporarily unavailable.");
        }
    }

    private static WorkspaceExportJobDto ToDto(WorkspaceExportJobEntity job) => new()
    {
        Id = job.Id,
        WorkspaceId = job.WorkspaceId,
        Status = job.Status,
        SizeBytes = job.SizeBytes,
        ErrorCode = string.IsNullOrWhiteSpace(job.LastErrorCode) ? null : job.LastErrorCode,
        ErrorMessage = string.IsNullOrWhiteSpace(job.LastErrorMessage) ? null : job.LastErrorMessage,
        CreatedAt = job.CreatedAt,
        CompletedAt = job.CompletedAt,
        ExpiresAt = job.ExpiresAt
    };

    private static WorkspaceException NotFound() => new(WorkspaceException.NotFound, "Workspace export not found.");
}
