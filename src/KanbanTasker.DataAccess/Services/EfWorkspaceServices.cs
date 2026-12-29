using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;
using Microsoft.EntityFrameworkCore;
using System.Data;

namespace KanbanTasker.DataAccess.Services;

public sealed class EfWorkspaceServices(IDbContextFactory<KanbanDbContext> dbContextFactory) : IWorkspaceServices
{
    public List<WorkspaceDto> GetWorkspaces()
        => GetWorkspaces(includeArchived: false);

    public List<WorkspaceDto> GetWorkspaces(bool includeArchived)
    {
        using var db = dbContextFactory.CreateDbContext();
        EnsureDefaultWorkspace(db);
        return QueryWorkspaces(db, includeArchived).ToList();
    }

    public WorkspaceDto? GetWorkspace(int workspaceId)
    {
        using var db = dbContextFactory.CreateDbContext();
        EnsureDefaultWorkspace(db);
        return QueryWorkspaces(db, includeArchived: false).SingleOrDefault(workspace => workspace.Id == workspaceId);
    }

    public RowOpResult<WorkspaceDto> SaveWorkspace(WorkspaceDto workspace)
    {
        var name = NormalizeName(workspace.Name);
        if (string.IsNullOrWhiteSpace(name))
        {
            return new RowOpResult<WorkspaceDto>(workspace) { Success = false, ErrorMessage = "Workspace name is required." };
        }

        using var db = dbContextFactory.CreateDbContext();
        EnsureDefaultWorkspace(db);
        WorkspaceEntity entity;
        if (workspace.Id == 0)
        {
            entity = new WorkspaceEntity
            {
                Name = name,
                Description = NormalizeDescription(workspace.Description),
                Slug = CreateSlug(name)
            };
            db.Workspaces.Add(entity);
        }
        else
        {
            entity = db.Workspaces.SingleOrDefault(item => item.Id == workspace.Id && item.ArchivedAt == null) ?? new WorkspaceEntity();
            if (entity.Id == 0)
            {
                return new RowOpResult<WorkspaceDto>(workspace) { Success = false, ErrorMessage = "Workspace not found." };
            }

            entity.Name = name;
            entity.Description = NormalizeDescription(workspace.Description);
        }

        db.SaveChanges();
        return new RowOpResult<WorkspaceDto>(ToDto(db, entity)) { Success = true };
    }

    public RowOpResult ArchiveWorkspace(int workspaceId)
    {
        using var db = dbContextFactory.CreateDbContext();
        using var transaction = db.Database.BeginTransaction(IsolationLevel.Serializable);
        EnsureDefaultWorkspace(db);
        var activeCount = db.Workspaces.Count(item => item.ArchivedAt == null);
        if (activeCount <= 1)
        {
            return new RowOpResult { Success = false, ErrorMessage = "At least one workspace is required." };
        }

        var workspace = db.Workspaces.SingleOrDefault(item => item.Id == workspaceId && item.ArchivedAt == null);
        if (workspace == null)
        {
            return new RowOpResult { Success = false, ErrorMessage = "Workspace not found." };
        }

        workspace.ArchivedAt = DateTimeOffset.UtcNow;
        db.SaveChanges();
        transaction.Commit();
        return new RowOpResult { Success = true };
    }

    public RowOpResult<WorkspaceDto> RestoreWorkspace(int workspaceId)
    {
        using var db = dbContextFactory.CreateDbContext();
        EnsureDefaultWorkspace(db);
        var workspace = db.Workspaces.SingleOrDefault(item => item.Id == workspaceId);
        if (workspace == null)
        {
            return new RowOpResult<WorkspaceDto>(new WorkspaceDto { Id = workspaceId })
            {
                Success = false,
                ErrorMessage = "Workspace not found."
            };
        }

        if (workspace.ArchivedAt is not null)
        {
            workspace.ArchivedAt = null;
            db.SaveChanges();
        }

        return new RowOpResult<WorkspaceDto>(ToDto(db, workspace)) { Success = true };
    }

    public RowOpResult<WorkspaceDeletionImpactDto> GetWorkspaceDeletionImpact(int workspaceId)
    {
        using var db = dbContextFactory.CreateDbContext();
        var workspace = db.Workspaces.AsNoTracking().SingleOrDefault(item => item.Id == workspaceId);
        if (workspace is null)
        {
            return new RowOpResult<WorkspaceDeletionImpactDto>(new WorkspaceDeletionImpactDto { WorkspaceId = workspaceId })
            {
                Success = false,
                ErrorMessage = "Workspace not found."
            };
        }

        if (workspace.ArchivedAt is null)
        {
            return new RowOpResult<WorkspaceDeletionImpactDto>(new WorkspaceDeletionImpactDto { WorkspaceId = workspaceId })
            {
                Success = false,
                ErrorCode = "workspace_must_be_archived",
                ErrorMessage = "Archive the workspace before deleting it permanently."
            };
        }

        return new RowOpResult<WorkspaceDeletionImpactDto>(BuildDeletionImpact(db, workspace)) { Success = true };
    }

    public RowOpResult DeleteWorkspacePermanently(int workspaceId)
    {
        using var db = dbContextFactory.CreateDbContext();
        using var transaction = db.Database.BeginTransaction();
        var workspace = db.Workspaces.SingleOrDefault(item => item.Id == workspaceId);
        if (workspace is null)
        {
            var alreadyDeleted = db.DeletedWorkspaces.Any(item => item.OriginalWorkspaceId == workspaceId);
            return new RowOpResult { Success = alreadyDeleted, ErrorMessage = alreadyDeleted ? null : "Workspace not found." };
        }

        if (workspace.ArchivedAt is null)
        {
            return new RowOpResult
            {
                Success = false,
                ErrorCode = "workspace_must_be_archived",
                ErrorMessage = "Archive the workspace before deleting it permanently."
            };
        }

        if (workspace.DeletionToken is not null)
        {
            return new RowOpResult
            {
                Success = false,
                ErrorCode = "workspace_deletion_in_progress",
                ErrorMessage = "Workspace deletion is already in progress."
            };
        }

        var now = DateTimeOffset.UtcNow;
        workspace.DeletionToken = Guid.NewGuid();
        workspace.DeletionStartedAt = now;
        var impact = BuildDeletionImpact(db, workspace);
        var taskIds = db.Tasks.AsNoTracking()
            .Where(task => task.Board != null && task.Board.WorkspaceId == workspaceId)
            .Select(task => task.Id)
            .ToList();
        if (taskIds.Count > 0)
        {
            db.Dependencies.Where(dependency => taskIds.Contains(dependency.BlockingTaskId) || taskIds.Contains(dependency.BlockedTaskId)).ExecuteDelete();
        }

        var attachments = db.Attachments.Where(attachment => attachment.WorkspaceId == workspaceId).ToList();
        foreach (var attachment in attachments.Where(attachment => !string.IsNullOrWhiteSpace(attachment.StoragePath)))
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

        db.Attachments.RemoveRange(attachments);
        db.UserFeedback.Where(feedback => feedback.WorkspaceId == workspaceId)
            .ExecuteUpdate(setters => setters.SetProperty(feedback => feedback.WorkspaceId, (int?)null));
        db.DeletedWorkspaces.Add(new DeletedWorkspaceEntity
        {
            OriginalWorkspaceId = workspaceId,
            CorrelationId = $"local-workspace-deletion:{workspaceId}:{workspace.DeletionToken:N}",
            DeletedAt = now,
            ExpiresAt = now.AddDays(365),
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
        db.Workspaces.Remove(workspace);
        db.SaveChanges();
        transaction.Commit();
        return new RowOpResult { Success = true };
    }

    private static WorkspaceDeletionImpactDto BuildDeletionImpact(KanbanDbContext db, WorkspaceEntity workspace)
    {
        var taskIds = db.Tasks.AsNoTracking()
            .Where(task => task.Board != null && task.Board.WorkspaceId == workspace.Id)
            .Select(task => task.Id);
        return new WorkspaceDeletionImpactDto
        {
            WorkspaceId = workspace.Id,
            WorkspaceName = workspace.Name,
            ArchivedAt = workspace.ArchivedAt!.Value,
            MemberCount = db.WorkspaceMembers.Count(member => member.WorkspaceId == workspace.Id),
            BoardCount = db.Boards.Count(board => board.WorkspaceId == workspace.Id),
            TaskCount = taskIds.Count(),
            ListCount = db.Lists.Count(list => list.WorkspaceId == workspace.Id),
            ListItemCount = db.ListItems.Count(item => item.List != null && item.List.WorkspaceId == workspace.Id),
            AttachmentCount = db.Attachments.Count(attachment => attachment.WorkspaceId == workspace.Id),
            AttachmentBytes = db.Attachments.Where(attachment => attachment.WorkspaceId == workspace.Id).Sum(attachment => (long?)attachment.SizeBytes) ?? 0,
            AiConversationCount = db.AiConversations.Count(conversation => conversation.WorkspaceId == workspace.Id),
            ReminderCount = db.TaskReminderJobs.Count(job => job.WorkspaceId == workspace.Id)
        };
    }

    private static IEnumerable<WorkspaceDto> QueryWorkspaces(KanbanDbContext db, bool includeArchived)
    {
        var query = db.Workspaces.AsNoTracking();
        if (!includeArchived)
        {
            query = query.Where(workspace => workspace.ArchivedAt == null);
        }

        return query
            .OrderBy(workspace => workspace.Name)
            .AsEnumerable()
            .Select(workspace => ToDto(db, workspace));
    }

    private static WorkspaceDto ToDto(KanbanDbContext db, WorkspaceEntity workspace) => new()
    {
        Id = workspace.Id,
        Name = workspace.Name,
        Description = workspace.Description,
        Slug = workspace.Slug,
        Role = "Owner",
        CreatedAt = workspace.CreatedAt,
        ArchivedAt = workspace.ArchivedAt,
        BoardCount = db.Boards.Count(board => board.WorkspaceId == workspace.Id),
        ListCount = db.Lists.Count(list => list.WorkspaceId == workspace.Id && list.ArchivedAt == null)
    };

    private static void EnsureDefaultWorkspace(KanbanDbContext db)
    {
        var workspace = db.Workspaces.OrderBy(item => item.Id).FirstOrDefault();
        if (workspace == null)
        {
            workspace = new WorkspaceEntity
            {
                Name = "My Workspace",
                Slug = "local-default"
            };
            db.Workspaces.Add(workspace);
            db.SaveChanges();
        }

        var changed = false;
        foreach (var board in db.Boards.Where(item => item.WorkspaceId == null))
        {
            board.WorkspaceId = workspace.Id;
            changed = true;
        }

        foreach (var list in db.Lists.Where(item => item.WorkspaceId == null))
        {
            list.WorkspaceId = workspace.Id;
            changed = true;
        }

        foreach (var tag in db.Tags.Where(item => item.WorkspaceId == null))
        {
            tag.WorkspaceId = workspace.Id;
            changed = true;
        }

        if (changed)
        {
            db.SaveChanges();
        }
    }

    private static string NormalizeName(string? name)
    {
        var normalized = name?.Trim() ?? string.Empty;
        return normalized.Length > 160 ? normalized[..160] : normalized;
    }

    private static string NormalizeDescription(string? description)
    {
        var normalized = description?.Trim() ?? string.Empty;
        return normalized.Length > 500 ? normalized[..500] : normalized;
    }

    private static string CreateSlug(string name)
    {
        var slug = new string(name.ToLowerInvariant().Select(character => char.IsLetterOrDigit(character) ? character : '-').ToArray());
        slug = string.Join('-', slug.Split('-', StringSplitOptions.RemoveEmptyEntries));
        return $"{(string.IsNullOrWhiteSpace(slug) ? "workspace" : slug)}-{Guid.NewGuid():N}";
    }
}
