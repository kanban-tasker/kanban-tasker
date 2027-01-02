using System.Data;
using System.Globalization;
using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Security;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Application.Workspaces;

public sealed class WorkspaceLifecycleService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    ICurrentUserAccessor currentUserAccessor,
    IWorkspaceOwnerAuthorizationService ownerAuthorization,
    IAttachmentBlobDeletionQueue blobDeletionQueue,
    IAccountSecurityRequestContextAccessor requestContextAccessor,
    IAccountSecurityAuditWriter auditWriter,
    IOptions<WorkspaceLifecycleOptions> options,
    TimeProvider timeProvider) : IWorkspaceLifecycleService
{
    public async Task<WorkspaceDeletionImpactDto> GetDeletionImpactAsync(
        int workspaceId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await ownerAuthorization.AuthorizeAsync(db, workspaceId, includeArchived: true, cancellationToken);
        var workspace = await db.Workspaces.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == workspaceId, cancellationToken)
            ?? throw NotFound();
        EnsureArchived(workspace);
        return await BuildImpactAsync(db, workspace, cancellationToken);
    }

    public async Task DeletePermanentlyAsync(
        int workspaceId,
        CancellationToken cancellationToken = default)
    {
        var currentUser = currentUserAccessor.GetCurrentUser();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var userProfileId = await ResolveUserProfileIdAsync(db, currentUser, cancellationToken)
            ?? throw NotFound();

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var workspace = await db.Workspaces.SingleOrDefaultAsync(item => item.Id == workspaceId, cancellationToken);
        if (workspace is null)
        {
            var deletedByActor = await db.DeletedWorkspaces.AsNoTracking().AnyAsync(
                deleted => deleted.OriginalWorkspaceId == workspaceId &&
                           deleted.DeletedByUserProfileId == userProfileId,
                cancellationToken);
            if (deletedByActor)
            {
                await transaction.CommitAsync(cancellationToken);
                return;
            }

            throw NotFound();
        }

        await ownerAuthorization.AuthorizeAsync(db, workspaceId, includeArchived: true, cancellationToken);
        EnsureArchived(workspace);
        if (workspace.DeletionToken is not null)
        {
            throw new WorkspaceException(
                WorkspaceException.DeletionInProgress,
                "Workspace deletion is already in progress.");
        }

        var hasActiveExport = await db.WorkspaceExportJobs.AsNoTracking().AnyAsync(
            job => job.WorkspaceId == workspaceId &&
                   (job.Status == WorkspaceExportStatuses.Queued || job.Status == WorkspaceExportStatuses.Processing),
            cancellationToken);
        if (hasActiveExport)
        {
            throw new WorkspaceException(
                WorkspaceException.ExportInProgress,
                "Finish or cancel the workspace export before deleting this workspace.");
        }

        var now = timeProvider.GetUtcNow();
        var deletionToken = Guid.NewGuid();
        workspace.DeletionToken = deletionToken;
        workspace.DeletionStartedAt = now;
        await db.SaveChangesAsync(cancellationToken);

        var impact = await BuildImpactAsync(db, workspace, cancellationToken);
        if (impact.TaskCount > 0)
        {
            // Keep both dependency checks in SQL so large workspaces cannot exhaust the parameter limit.
            var taskIds = db.Tasks.AsNoTracking()
                .Where(task => task.Board != null && task.Board.WorkspaceId == workspaceId)
                .Select(task => task.Id);
            await db.Dependencies
                .Where(dependency => taskIds.Contains(dependency.BlockingTaskId) || taskIds.Contains(dependency.BlockedTaskId))
                .ExecuteDeleteAsync(cancellationToken);
        }

        var attachments = await db.Attachments
            .Where(attachment => attachment.WorkspaceId == workspaceId)
            .ToListAsync(cancellationToken);
        foreach (var attachment in attachments)
        {
            if (!string.IsNullOrWhiteSpace(attachment.BlobName))
            {
                await blobDeletionQueue.EnqueueAsync(
                    db,
                    attachment.BlobName,
                    attachment.Id,
                    "workspace_permanent_deletion",
                    cancellationToken);
            }

            if (!string.IsNullOrWhiteSpace(attachment.StoragePath))
            {
                db.LocalFileDeletionJobs.Add(new LocalFileDeletionJobEntity
                {
                    StoragePath = attachment.StoragePath.Trim(),
                    Reason = "workspace_permanent_deletion",
                    Status = "queued",
                    NextAttemptAt = now,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }
        }

        db.Attachments.RemoveRange(attachments);
        await db.UserFeedback
            .Where(feedback => feedback.WorkspaceId == workspaceId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(feedback => feedback.WorkspaceId, (int?)null), cancellationToken);

        var correlationId = $"workspace_deletion:{workspaceId}:{deletionToken:N}";
        db.DeletedWorkspaces.Add(new DeletedWorkspaceEntity
        {
            OriginalWorkspaceId = workspaceId,
            DeletedByUserProfileId = userProfileId,
            CorrelationId = correlationId,
            DeletedAt = now,
            ExpiresAt = now.AddDays(Math.Clamp(options.Value.TombstoneRetentionDays, 1, 3650)),
            MemberCount = impact.MemberCount,
            BoardCount = impact.BoardCount,
            TaskCount = impact.TaskCount,
            ListCount = impact.ListCount,
            ListItemCount = impact.ListItemCount,
            AttachmentCount = impact.AttachmentCount,
            AttachmentBytes = impact.AttachmentBytes,
            AiConversationCount = impact.AiConversationCount,
            ReminderCount = impact.ReminderCount
        });
        auditWriter.Add(db, CreateAuditEvent(currentUser, userProfileId, correlationId, impact, now));
        await db.AiDirectChatOperations.Where(operation => operation.WorkspaceId == workspaceId)
            .ExecuteDeleteAsync(cancellationToken);
        db.Workspaces.Remove(workspace);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<int> PurgeExpiredTombstonesAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var now = timeProvider.GetUtcNow();
        var batchSize = Math.Clamp(options.Value.CleanupBatchSize, 1, 500);
        var tombstoneIds = await GetExpiredTombstoneIdsAsync(
            db,
            now,
            batchSize,
            cancellationToken);

        if (tombstoneIds.Count == 0)
        {
            return 0;
        }

        return await db.DeletedWorkspaces
            .Where(tombstone => tombstoneIds.Contains(tombstone.Id))
            .ExecuteDeleteAsync(cancellationToken);
    }

    private static async Task<List<long>> GetExpiredTombstoneIdsAsync(
        KanbanDbContext db,
        DateTimeOffset now,
        int batchSize,
        CancellationToken cancellationToken)
    {
        if (db.Database.IsSqlite())
        {
            return await db.DeletedWorkspaces
                .FromSqlInterpolated($"""
                    SELECT *
                    FROM "DeletedWorkspaces"
                    WHERE julianday("ExpiresAt") <= julianday({now})
                    ORDER BY julianday("ExpiresAt"), "Id"
                    LIMIT {batchSize}
                    """)
                .AsNoTracking()
                .Select(tombstone => tombstone.Id)
                .ToListAsync(cancellationToken);
        }

        return await db.DeletedWorkspaces
            .Where(tombstone => tombstone.ExpiresAt <= now)
            .OrderBy(tombstone => tombstone.ExpiresAt)
            .ThenBy(tombstone => tombstone.Id)
            .Take(batchSize)
            .Select(tombstone => tombstone.Id)
            .ToListAsync(cancellationToken);
    }

    private static async Task<WorkspaceDeletionImpactDto> BuildImpactAsync(
        KanbanDbContext db,
        WorkspaceEntity workspace,
        CancellationToken cancellationToken)
    {
        var taskIds = db.Tasks.AsNoTracking()
            .Where(task => task.Board != null && task.Board.WorkspaceId == workspace.Id)
            .Select(task => task.Id);
        return new WorkspaceDeletionImpactDto
        {
            WorkspaceId = workspace.Id,
            WorkspaceName = workspace.Name,
            ArchivedAt = workspace.ArchivedAt!.Value,
            MemberCount = await db.WorkspaceMembers.CountAsync(member => member.WorkspaceId == workspace.Id, cancellationToken),
            BoardCount = await db.Boards.CountAsync(board => board.WorkspaceId == workspace.Id, cancellationToken),
            TaskCount = await taskIds.CountAsync(cancellationToken),
            ListCount = await db.Lists.CountAsync(list => list.WorkspaceId == workspace.Id, cancellationToken),
            ListItemCount = await db.ListItems.CountAsync(item => item.List != null && item.List.WorkspaceId == workspace.Id, cancellationToken),
            AttachmentCount = await db.Attachments.CountAsync(attachment => attachment.WorkspaceId == workspace.Id, cancellationToken),
            AttachmentBytes = await db.Attachments
                .Where(attachment => attachment.WorkspaceId == workspace.Id)
                .SumAsync(attachment => (long?)attachment.SizeBytes, cancellationToken) ?? 0,
            AiConversationCount = await db.AiConversations.CountAsync(conversation => conversation.WorkspaceId == workspace.Id, cancellationToken),
            ReminderCount = await db.TaskReminderJobs.CountAsync(job => job.WorkspaceId == workspace.Id, cancellationToken)
        };
    }

    private async Task<int?> ResolveUserProfileIdAsync(
        KanbanDbContext db,
        CurrentUser currentUser,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserProfileId is { } id)
        {
            return await db.UserProfiles.AsNoTracking()
                .Where(user => user.Id == id)
                .Select(user => (int?)user.Id)
                .SingleOrDefaultAsync(cancellationToken);
        }

        return await db.UserProfiles.AsNoTracking()
            .Where(user => user.Provider == currentUser.Provider && user.SubjectId == currentUser.SubjectId)
            .Select(user => (int?)user.Id)
            .SingleOrDefaultAsync(cancellationToken);
    }

    private AccountSecurityAuditEvent CreateAuditEvent(
        CurrentUser currentUser,
        int userProfileId,
        string correlationId,
        WorkspaceDeletionImpactDto impact,
        DateTimeOffset now) =>
        new(
            userProfileId,
            AccountSecurityEventNames.WorkspaceDeleted,
            AccountSecurityEventNames.ResultSuccess,
            currentUser.Provider,
            currentUser.Email,
            !string.IsNullOrWhiteSpace(currentUser.Email),
            null,
            now,
            requestContextAccessor.Capture(),
            correlationId,
            new Dictionary<string, string?>
            {
                ["workspaceId"] = impact.WorkspaceId.ToString(CultureInfo.InvariantCulture),
                ["memberCount"] = impact.MemberCount.ToString(CultureInfo.InvariantCulture),
                ["boardCount"] = impact.BoardCount.ToString(CultureInfo.InvariantCulture),
                ["taskCount"] = impact.TaskCount.ToString(CultureInfo.InvariantCulture),
                ["listCount"] = impact.ListCount.ToString(CultureInfo.InvariantCulture),
                ["attachmentCount"] = impact.AttachmentCount.ToString(CultureInfo.InvariantCulture),
                ["attachmentBytes"] = impact.AttachmentBytes.ToString(CultureInfo.InvariantCulture)
            });

    private static void EnsureArchived(WorkspaceEntity workspace)
    {
        if (workspace.ArchivedAt is null)
        {
            throw new WorkspaceException(
                WorkspaceException.MustBeArchived,
                "Archive the workspace before deleting it permanently.");
        }
    }

    private static WorkspaceException NotFound() =>
        new(WorkspaceException.NotFound, "Workspace not found.");
}

public static class WorkspaceExportStatuses
{
    public const string Queued = "queued";
    public const string Processing = "processing";
    public const string Completed = "completed";
    public const string Failed = "failed";
    public const string Canceled = "canceled";
    public const string Expired = "expired";
}
