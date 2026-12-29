using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public async Task<AiWorkspaceContextDto> ReadAiWorkspaceContextAsync(
        int accountId,
        int workspaceId,
        AiWorkspaceContextQuery query,
        CancellationToken cancellationToken)
    {
        var result = await ReadAsync<AiWorkspaceContextDto>(new(accountId, workspaceId, 1, null, null), async db =>
        {
            var boards = await ReadContextBoardsAsync(db, workspaceId, query.BoardId, query.Profile, cancellationToken);
            var ids = boards.Select(board => board.Id).ToArray();
            var tasks = db.Tasks.AsNoTracking().Where(task => ids.Contains(task.BoardId) && !task.IsArchived &&
                (query.Profile != "android-v1" || task.ArchivedAt == null));

            var count = await tasks.LongCountAsync(cancellationToken);

            var ordered = OrderContextTasks(db, tasks, query);
            var selected = await ordered.Take(200).Select(task => new AiContextTaskDto(task.Id, task.BoardId, task.Title,
                task.Category, task.ColorKey, task.Tags, task.PositionKey, task.DueAt, task.StartAt, task.EndAt,
                Array.Empty<TaskActivityEntryDto>(),
                task.Steps.OrderBy(step => step.Position).ThenBy(step => step.Id).Take(query.Profile == "winui-v1" ? 5 : 0)
                    .Select(step => new TaskStepPreviewDto(step.Id, step.Title, step.IsComplete, step.Position)).ToList()))
                .ToListAsync(cancellationToken);
            var activity = query.Profile == "winui-v1"
                ? await ReadLatestContextActivityAsync(db, tasks, cancellationToken)
                : await ReadContextActivityAsync(db, selected, query.Profile, cancellationToken);
            var withActivity = selected.Select(task => task with
            {
                ActivityEntries = query.Profile == "winui-v1" ? [] : activity.Where(entry => entry.TaskId == task.Id).ToArray()
            }).ToArray();
            var name = await db.Workspaces.Where(workspace => workspace.Id == workspaceId).Select(workspace => workspace.Name)
                .SingleAsync(cancellationToken);
            var snapshot = new AiWorkspaceContextDto(workspaceId, name, query.Profile, string.Empty, count, boards, withActivity)
            {
                ActivityEntries = query.Profile == "winui-v1" ? activity : []
            };

            return ((IReadOnlyList<AiWorkspaceContextDto>)[snapshot],
                (PagePosition?)null, (long?)null, (PageCountsDto?)null, (ListItemPageCountsDto?)null);
        }, cancellationToken, includeWorkspaceRevisions: true);

        return result.Items[0] with
        {
            CollectionVersion = result.Version
        };
    }

    private static async Task<IReadOnlyList<AiContextBoardDto>> ReadContextBoardsAsync(
        KanbanDbContext db,
        int workspaceId,
        int? selectedBoardId,
        string profile,
        CancellationToken cancellationToken)
    {
        var query = db.Boards.AsNoTracking().Where(board => board.WorkspaceId == workspaceId &&
            (profile == "web-v1" || board.ArchivedAt == null) &&
            (!selectedBoardId.HasValue || board.Id == selectedBoardId));
        var boards = await query.OrderBy(board => board.Name).ThenBy(board => board.Id).Take(201)
            .Select(board => new { board.Id, board.Name }).ToListAsync(cancellationToken);

        if (selectedBoardId.HasValue && boards.Count == 0)
        {
            throw new CollectionPageException("paging_resource_not_found", "The requested board was not found.");
        }

        if (boards.Count > 200)
        {
            throw ContextScopeLimit();
        }

        var ids = boards.Select(board => board.Id).ToArray();
        var columns = await db.Columns.AsNoTracking().Where(column => ids.Contains(column.BoardId))
            .OrderBy(column => column.BoardId).ThenBy(column => column.Position).ThenBy(column => column.Id).Take(2001)
            .Select(column => new { column.BoardId, Value = new AiContextColumnDto(column.Id, column.ColumnName, column.Position) })
            .ToListAsync(cancellationToken);

        if (columns.Count > 2000)
        {
            throw ContextScopeLimit();
        }

        return boards.Select(board => new AiContextBoardDto(board.Id, board.Name,
                    columns.Where(column => column.BoardId == board.Id).Select(column => column.Value).ToArray())).ToArray();
    }

    private static IOrderedQueryable<TaskEntity> OrderContextTasks(
        KanbanDbContext db,
        IQueryable<TaskEntity> tasks,
        AiWorkspaceContextQuery query)
    {
        if (query.Profile == "web-v1")
        {
            var zone = TaskDatabaseTimeZone(db, query.TimeZoneId);

            return tasks.OrderBy(task => TaskDueSortFunctions.SortTicks(task.DueAt, task.StartAt, task.EndAt, zone) ?? long.MaxValue)
                .ThenBy(task => task.BoardId).ThenBy(task => task.PositionKey).ThenBy(task => task.Id);
        }

        if (query.Profile is "winui-v1" or "ios-v1")
        {
            return tasks.OrderBy(task => TaskDueSortFunctions.SortTicks(task.DueAt, task.DueAt, null, "UTC") ?? long.MaxValue)
                        .ThenBy(task => task.BoardId).ThenBy(task => task.Category).ThenBy(task => task.PositionKey).ThenBy(task => task.Id);
        }

        return tasks.OrderBy(task => TaskDueSortFunctions.SortTicks(task.DueAt, task.DueAt, null, "UTC") ?? long.MaxValue)
            .ThenBy(task => task.Board!.Name).ThenBy(task => task.BoardId).ThenBy(task => task.Category)
            .ThenBy(task => task.PositionKey).ThenBy(task => task.Id);
    }

    private static async Task<IReadOnlyList<TaskActivityEntryDto>> ReadContextActivityAsync(
        KanbanDbContext db,
        IReadOnlyList<AiContextTaskDto> tasks,
        string profile,
        CancellationToken cancellationToken)
    {
        var ids = tasks.Select(task => task.Id).ToArray();
        var query = db.TaskActivityEntries.AsNoTracking().Where(entry => ids.Contains(entry.TaskId) && entry.DeletedAt == null);
        // At most three rows per selected task. SQL bounds this intermediate set to 600;
        // profile-specific stable ordering then chooses the existing global thirty.
        var limited = query.Where(entry => db.TaskActivityEntries.Count(newer => newer.TaskId == entry.TaskId && newer.DeletedAt == null &&
            (TaskDueSortFunctions.SortTicks(newer.CreatedAt, newer.CreatedAt, null, "UTC") > TaskDueSortFunctions.SortTicks(entry.CreatedAt, entry.CreatedAt, null, "UTC") ||
            (TaskDueSortFunctions.SortTicks(newer.CreatedAt, newer.CreatedAt, null, "UTC") == TaskDueSortFunctions.SortTicks(entry.CreatedAt, entry.CreatedAt, null, "UTC") && newer.Id > entry.Id))) < 3);
        var candidates = await limited.Take(600).Select(entry => new TaskActivityEntryDto
        {
            Id = entry.Id,
            TaskId = entry.TaskId,
            Body = entry.Body,
            AuthorUserProfileId = entry.AuthorUserProfileId,
            AuthorDisplayName = entry.AuthorDisplayName,
            CreatedAt = entry.CreatedAt,
            UpdatedAt = entry.UpdatedAt
        }).ToListAsync(cancellationToken);
        var positions = tasks.Select((task, index) => (task.Id, index)).ToDictionary(item => item.Id, item => item.index);

        return (profile is not ("android-v1" or "ios-v1")
            ? candidates.OrderByDescending(entry => entry.CreatedAt).ThenByDescending(entry => entry.Id)
            : candidates.OrderByDescending(entry => entry.CreatedAt).ThenBy(entry => positions[entry.TaskId]).ThenByDescending(entry => entry.Id))
            .Take(30).ToArray();
    }

    private static async Task<IReadOnlyList<TaskActivityEntryDto>> ReadLatestContextActivityAsync(
        KanbanDbContext db,
        IQueryable<TaskEntity> authorizedTasks,
        CancellationToken cancellationToken)
    {
        var taskIds = authorizedTasks.Select(task => task.Id);
        var query = db.TaskActivityEntries.AsNoTracking().Where(entry => entry.DeletedAt == null && taskIds.Contains(entry.TaskId));

        var ordered = db.Database.IsSqlite()
            ? query.OrderByDescending(entry => SqliteDateFunctions.UtcTicks(entry.CreatedAt)).ThenByDescending(entry => entry.Id)
            : query.OrderByDescending(entry => entry.CreatedAt).ThenByDescending(entry => entry.Id);

        return await ordered.Take(30).Select(entry => new TaskActivityEntryDto
        {
            Id = entry.Id,
            TaskId = entry.TaskId,
            Body = entry.Body,
            AuthorUserProfileId = entry.AuthorUserProfileId,
            AuthorDisplayName = entry.AuthorDisplayName,
            CreatedAt = entry.CreatedAt,
            UpdatedAt = entry.UpdatedAt
        }).ToListAsync(cancellationToken);
    }

    private static CollectionPageException ContextScopeLimit() => new("ai_context_scope_too_large",
        "This context exceeds 200 boards or 2,000 columns. Choose a single board or reduce that board's columns before trying again.");
}
