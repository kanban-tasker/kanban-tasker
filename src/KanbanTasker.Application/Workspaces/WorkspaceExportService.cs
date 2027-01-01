using KanbanTasker.Application.Identity;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Application.Workspaces;

public sealed class WorkspaceExportService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    ICurrentUserAccessor currentUserAccessor) : IWorkspaceExportService
{
    public async Task<IReadOnlyList<WorkspaceImportRequestDto>> ExportCurrentUserWorkspacesAsync(
        CancellationToken cancellationToken = default)
    {
        var currentUser = currentUserAccessor.GetCurrentUser();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var userProfileId = await ResolveUserProfileIdAsync(db, currentUser, cancellationToken);
        if (userProfileId is null)
        {
            return [];
        }

        var workspaces = await db.WorkspaceMembers.AsNoTracking()
            .Where(member => member.UserProfileId == userProfileId
                             && member.Workspace != null
                             && member.Workspace.ArchivedAt == null)
            .Select(member => member.Workspace!)
            .OrderBy(workspace => workspace.Name)
            .ToListAsync(cancellationToken);

        var exports = new List<WorkspaceImportRequestDto>(workspaces.Count);
        foreach (var workspace in workspaces)
        {
            exports.Add(await ExportWorkspaceAsync(db, workspace, cancellationToken));
        }

        return exports;
    }

    private static async Task<int?> ResolveUserProfileIdAsync(
        KanbanDbContext db,
        CurrentUser currentUser,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserProfileId is { } userProfileId)
        {
            return await db.UserProfiles.AsNoTracking()
                .Where(user => user.Id == userProfileId)
                .Select(user => (int?)user.Id)
                .SingleOrDefaultAsync(cancellationToken);
        }

        return await db.UserProfiles.AsNoTracking()
            .Where(user => user.Provider == currentUser.Provider && user.SubjectId == currentUser.SubjectId)
            .Select(user => (int?)user.Id)
            .SingleOrDefaultAsync(cancellationToken);
    }

    internal static async Task<WorkspaceImportRequestDto> ExportWorkspaceAsync(
        KanbanDbContext db,
        WorkspaceEntity workspace,
        CancellationToken cancellationToken)
    {
        var workspaceId = workspace.Id;
        var boards = await db.Boards.AsNoTracking()
            .Where(board => board.WorkspaceId == workspaceId)
            .OrderBy(board => board.Name)
            .ToListAsync(cancellationToken);
        var boardIds = boards.Select(board => board.Id).ToList();
        var tasks = await TaskGraphReads.ExportAsync(db, boardIds, cancellationToken);
        var taskIds = tasks.Select(task => task.Id).ToList();
        var lists = await db.Lists.AsNoTracking()
            .Where(list => list.WorkspaceId == workspaceId)
            .OrderBy(list => list.SortOrder)
            .ToListAsync(cancellationToken);
        var listIds = lists.Select(list => list.Id).ToList();
        var sqlite = db.Database.IsSqlite();
        var attachments = await db.Attachments.AsNoTracking()
            .Where(sqlite
                ? attachment => EF.Parameter(taskIds).Contains(attachment.TaskId)
                : attachment => taskIds.Contains(attachment.TaskId))
            .Where(attachment => attachment.DeletedAt == null && attachment.UploadStatus == "active")
            .OrderBy(attachment => attachment.TaskId)
            .ThenBy(attachment => attachment.FileName)
            .Select(attachment => new WorkspaceAttachmentExportDto
            {
                Id = attachment.Id,
                WorkspaceId = attachment.WorkspaceId,
                TaskId = attachment.TaskId,
                FileName = attachment.FileName,
                OriginalFileName = attachment.OriginalFileName,
                ContentType = attachment.ContentType,
                SizeBytes = attachment.SizeBytes,
                Sha256 = attachment.Sha256,
                CreatedAt = attachment.CreatedAt
            })
            .ToListAsync(cancellationToken);

        return new WorkspaceImportRequestDto
        {
            Workspace = new WorkspaceDto
            {
                Id = workspace.Id,
                Name = workspace.Name,
                Description = workspace.Description,
                Slug = workspace.Slug,
                CreatedAt = workspace.CreatedAt,
                ArchivedAt = workspace.ArchivedAt,
                BoardCount = boards.Count,
                ListCount = lists.Count
            },
            Boards = boards.Select(board => board.ToDto(includeTasks: false)).ToList(),
            Columns = (await db.Columns.AsNoTracking()
                    .Where(sqlite
                        ? column => EF.Parameter(boardIds).Contains(column.BoardId)
                        : column => boardIds.Contains(column.BoardId))
                    .OrderBy(column => column.BoardId)
                    .ThenBy(column => column.Position)
                    .ToListAsync(cancellationToken))
                .Select(column => column.ToDto())
                .ToList(),
            Tasks = tasks.Select(task => task.ToDto()).ToList(),
            Steps = tasks.SelectMany(task => task.Steps)
                .OrderBy(step => step.TaskId)
                .ThenBy(step => step.Position)
                .Select(step => step.ToDto())
                .ToList(),
            ActivityEntries = tasks.SelectMany(task => task.ActivityEntries)
                .Where(activity => activity.DeletedAt == null)
                .OrderBy(activity => activity.TaskId)
                .ThenByDescending(activity => activity.CreatedAt)
                .Select(activity => activity.ToDto())
                .ToList(),
            NoteVersions = tasks.SelectMany(task => task.NoteVersions)
                .OrderBy(note => note.TaskId)
                .ThenBy(note => note.Version)
                .Select(note => note.ToDto())
                .ToList(),
            Dependencies = tasks.SelectMany(task => task.BlockingDependencies)
                .Select(dependency => dependency.ToDto())
                .ToList(),
            Tags = (await db.Tags.AsNoTracking()
                    .Where(tag => tag.WorkspaceId == workspaceId)
                    .OrderBy(tag => tag.Name)
                    .ToListAsync(cancellationToken))
                .Select(tag => tag.ToDto())
                .ToList(),
            Lists = lists.Select(list => list.ToDto(includeItems: false)).ToList(),
            ListItems = (await db.ListItems.AsNoTracking()
                    .Where(sqlite
                        ? item => EF.Parameter(listIds).Contains(item.ListId)
                        : item => listIds.Contains(item.ListId))
                    .OrderBy(item => item.ListId)
                    .ThenBy(item => item.SortOrder)
                    .ToListAsync(cancellationToken))
                .Select(item => item.ToDto())
                .ToList(),
            Attachments = attachments,
            AttachmentCount = attachments.Count
        };
    }
}
