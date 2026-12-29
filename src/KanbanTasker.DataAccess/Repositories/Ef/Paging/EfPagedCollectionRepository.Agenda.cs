using System.Text.Json;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public Task<CollectionPageResult<AgendaTaskDto>> ReadAgendaTasksAsync(
        CollectionPageRead read,
        string section,
        AgendaQuery filters,
        CancellationToken cancellationToken) =>
        filters.Profile == AgendaTaskProfile.ScheduledWidget
            ? ReadScheduledWidgetTasksAsync(read, filters, cancellationToken)
            : ReadAsync(read, async db =>
        {
            var workspaceIds = db.WorkspaceMembers.Where(member => member.UserProfileId == read.AccountId && member.Workspace != null &&
                member.Workspace.ArchivedAt == null && member.Workspace.DeletionToken == null).Select(member => member.WorkspaceId);

            if (read.WorkspaceId != 0)
            {
                workspaceIds = workspaceIds.Where(id => id == read.WorkspaceId);
            }

            var tasks = db.Tasks.AsNoTracking().Where(task => task.Board != null && task.Board.ArchivedAt == null &&
                            task.Board.WorkspaceId.HasValue && workspaceIds.Contains(task.Board.WorkspaceId.Value) && (filters.IncludeArchived || !task.IsArchived));

            if (filters.BoardId.HasValue)
            {
                tasks = tasks.Where(task => task.BoardId == filters.BoardId);
            }

            if (filters.ExcludeCompleted)
            {
                tasks = tasks.Where(task => task.FinishedAt == null);
            }

            if (!string.IsNullOrEmpty(filters.Query))
            {
                var collation = PagingTextCollation(db);
                tasks = tasks.Where(task => EF.Functions.Collate(PagingTextFunctions.Fold(task.Title), collation).Contains(PagingTextFunctions.Fold(filters.Query)) ||
                    EF.Functions.Collate(PagingTextFunctions.Fold(task.Description), collation).Contains(PagingTextFunctions.Fold(filters.Query)) ||
                    EF.Functions.Collate(PagingTextFunctions.Fold(task.Tags), collation).Contains(PagingTextFunctions.Fold(filters.Query)));
            }

            if (!string.IsNullOrEmpty(filters.Priority) && !filters.Priority.Equals("All", StringComparison.OrdinalIgnoreCase))
            {
                tasks = tasks.Where(task => task.ColorKey == filters.Priority);
            }

            if (!string.IsNullOrEmpty(filters.ColumnName) && !filters.ColumnName.Equals("All", StringComparison.OrdinalIgnoreCase))
            {
                tasks = tasks.Where(task => task.Category == filters.ColumnName);
            }

            if (!string.IsNullOrEmpty(filters.Tag))
            {
                tasks = tasks.Where(task => task.Tags.Contains(filters.Tag));
            }

            var from = filters.From?.UtcTicks ?? 0;
            var to = filters.To?.UtcTicks ?? long.MaxValue;

            if (section is "today-due" or "today-overdue")
            {
                var dated = DashboardDates(tasks, filters.From!.Value);
                tasks = (section == "today-overdue"
                    ? dated.Where(row => row.Boundary < from)
                    : dated.Where(row => row.Boundary >= from && row.Boundary < to))
                    .Select(row => row.Task);
            }

            if (section == "calendar")
            {
                tasks = tasks.Where(task => task.DueAt != null &&
                            TaskDueSortFunctions.SortTicks(task.DueAt, task.DueAt, null, "UTC") >= from &&
                            TaskDueSortFunctions.SortTicks(task.DueAt, task.DueAt, null, "UTC") < to);
            }

            var count = read.After is null ? await tasks.LongCountAsync(cancellationToken) : (long?)null;
            var widgetOrder = filters.Order == AgendaTaskOrder.Widget;
            var duePriority = filters.Order == AgendaTaskOrder.DuePriority;
            var titleCollation = PagingTextCollation(db);

            var rows = tasks.Select(task => new AgendaPageRow
            {
                Task = new AgendaTaskDto
                {
                    Id = task.Id,
                    BoardId = task.BoardId,
                    WorkspaceId = task.Board!.WorkspaceId!.Value,
                    WorkspaceName = task.Board.Workspace!.Name,
                    BoardName = task.Board.Name,
                    ColumnName = task.Category,
                    Title = task.Title,
                    Description = task.Description,
                    Category = task.Category,
                    PositionKey = task.PositionKey,
                    ColorKey = task.ColorKey,
                    Tags = task.Tags,
                    IsArchived = task.IsArchived,
                    IsTitleCollapsed = task.IsTitleCollapsed,
                    CreatedAt = task.CreatedAt,
                    UpdatedAt = task.UpdatedAt,
                    StartAt = task.StartAt,
                    DueAt = task.DueAt,
                    EndAt = task.EndAt,
                    FinishedAt = task.FinishedAt,
                    ArchivedAt = task.ArchivedAt,
                    ReminderOffsetMinutes = task.ReminderOffsetMinutes,
                    RecurrenceKind = task.RecurrenceKind,
                    RecurrenceBehavior = task.RecurrenceBehavior,
                    RecurrenceInterval = task.RecurrenceInterval,
                    RecurrenceTargetColumn = task.RecurrenceTargetColumn,
                    RecurrenceSourceTaskId = task.RecurrenceSourceTaskId,
                    ChecklistCount = task.Steps.Count,
                    CompletedChecklistCount = task.Steps.Count(step => step.IsComplete)
                },
                Rank = duePriority ? (EF.Functions.Collate(task.ColorKey + "#", titleCollation) == "High#" ? 0 :
                    EF.Functions.Collate(task.ColorKey + "#", titleCollation) == "Medium#" ? 1 :
                    EF.Functions.Collate(task.ColorKey + "#", titleCollation) == "Low#" ? 2 : 3) :
                    widgetOrder ? (task.ColorKey.ToUpper() + "#" == "CRITICAL#" ? 0 : task.ColorKey.ToUpper() + "#" == "HIGH#" ? 1 :
                    task.ColorKey.ToUpper() + "#" == "MEDIUM#" ? 2 : task.ColorKey.ToUpper() + "#" == "LOW#" ? 3 : 4) :
                    section != "my-plate" ? 0 : task.ColorKey.ToUpper() == "CRITICAL" ? 0 : task.ColorKey.ToUpper() == "HIGH" ? 1 :
                    task.ColorKey.ToUpper() == "MEDIUM" ? 2 : task.ColorKey.ToUpper() == "LOW" ? 3 : task.ColorKey.ToUpper() == "NONE" || widgetOrder ? 4 : 5,
                DueTicks = TaskDueSortFunctions.SortTicks(task.DueAt, task.DueAt, null, "UTC") ?? long.MaxValue,
                WorkspaceOrder = section == "today-due" || section == "today-overdue" ? "" : task.Board.Workspace.Name,
                TitleOrder = widgetOrder ? EF.Functions.Collate(PagingTextFunctions.Fold(task.Title), titleCollation) : ""
            });

            if (widgetOrder)
            {
                return await ReadWidgetAgendaPageAsync(rows, read, filters.AnchorTaskId, filters.BeforeTaskId, count, cancellationToken);
            }

            var after = read.After;
            var includeAnchorId = 0;

            var backward = filters.BeforeTaskId.HasValue;

            if (after is null && (filters.AnchorTaskId ?? filters.BeforeTaskId) is { } anchorId)
            {
                var anchor = await rows.Where(row => row.Task.Id == anchorId)
                    .Select(row => new { row.Task.Id, row.Rank, row.DueTicks, row.WorkspaceOrder, row.Task.BoardName })
                    .SingleOrDefaultAsync(cancellationToken)
                    ?? throw new CollectionPageException("paging_resource_not_found", "The requested collection anchor was not found.");
                after = new(anchor.Id, JsonSerializer.Serialize(new[] { anchor.WorkspaceOrder, anchor.BoardName }),
                    anchor.DueTicks, anchor.Rank);
                includeAnchorId = filters.AnchorTaskId.HasValue ? anchorId : 0;
            }

            if (after is not null)
            {
                rows = SeekAgendaPosition(rows, after, includeAnchorId, backward, duePriority);
            }

            var ordered = duePriority ? OrderDuePriorityAgenda(rows, backward) : backward
                ? rows.OrderByDescending(row => row.Rank).ThenByDescending(row => row.DueTicks).ThenByDescending(row => row.WorkspaceOrder)
                    .ThenByDescending(row => row.Task.BoardName).ThenByDescending(row => row.Task.Id)
                : rows.OrderBy(row => row.Rank).ThenBy(row => row.DueTicks).ThenBy(row => row.WorkspaceOrder)
                    .ThenBy(row => row.Task.BoardName).ThenBy(row => row.Task.Id);

            var items = await ordered.Take(read.PageSize + 1).ToListAsync(cancellationToken);

            var sliced = Slice(items, read.PageSize, row => new(row.Task.Id,
                JsonSerializer.Serialize(new[] { row.WorkspaceOrder, row.Task.BoardName }), row.DueTicks, row.Rank), count);
            var displayed = backward ? sliced.Items.Reverse() : sliced.Items;

            return ((IReadOnlyList<AgendaTaskDto>)displayed.Select(row => row.Task).ToArray(), sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts);
        }, cancellationToken, includeWorkspaceRevisions: true);

    private static IQueryable<AgendaPageRow> AfterAgendaPosition(
        IQueryable<AgendaPageRow> query,
        PagePosition after,
        int includeAnchorId = 0)
    {
        var names = JsonSerializer.Deserialize<string[]>(after.Text);

        if (names is not { Length: 2 })
        {
            throw new CollectionPageException("paging_cursor_invalid", "The agenda cursor is invalid.");
        }

        var workspace = names[0];
        var board = names[1];

        return query.Where(row => row.Task.Id == includeAnchorId || row.Rank > after.ParentId ||
            (row.Rank == after.ParentId && row.DueTicks > after.Order) ||
            (row.Rank == after.ParentId && row.DueTicks == after.Order && string.Compare(row.WorkspaceOrder, workspace) > 0) ||
            (row.Rank == after.ParentId && row.DueTicks == after.Order && row.WorkspaceOrder == workspace && string.Compare(row.Task.BoardName, board) > 0) ||
            (row.Rank == after.ParentId && row.DueTicks == after.Order && row.WorkspaceOrder == workspace && row.Task.BoardName == board && row.Task.Id > after.Id));
    }

    private static IQueryable<AgendaPageRow> BeforeAgendaPosition(IQueryable<AgendaPageRow> query, PagePosition before)
    {
        var names = JsonSerializer.Deserialize<string[]>(before.Text);

        if (names is not { Length: 2 })
        {
            throw new CollectionPageException("paging_cursor_invalid", "The agenda cursor is invalid.");
        }

        var workspace = names[0];
        var board = names[1];

        return query.Where(row => row.Rank < before.ParentId ||
            row.Rank == before.ParentId && row.DueTicks < before.Order ||
            row.Rank == before.ParentId && row.DueTicks == before.Order && string.Compare(row.WorkspaceOrder, workspace) < 0 ||
            row.Rank == before.ParentId && row.DueTicks == before.Order && row.WorkspaceOrder == workspace && string.Compare(row.Task.BoardName, board) < 0 ||
            row.Rank == before.ParentId && row.DueTicks == before.Order && row.WorkspaceOrder == workspace && row.Task.BoardName == board && row.Task.Id < before.Id);
    }

    private static IQueryable<AgendaPageRow> SeekAgendaPosition(
        IQueryable<AgendaPageRow> rows,
        PagePosition position,
        int includeAnchorId,
        bool backward,
        bool duePriority) => duePriority
            ? SeekDuePriorityAgenda(rows, position, includeAnchorId, backward)
            : backward ? BeforeAgendaPosition(rows, position) : AfterAgendaPosition(rows, position, includeAnchorId);

    private static IOrderedQueryable<AgendaPageRow> OrderDuePriorityAgenda(IQueryable<AgendaPageRow> rows, bool backward) => backward
        ? rows.OrderByDescending(row => row.DueTicks).ThenByDescending(row => row.Rank).ThenByDescending(row => row.WorkspaceOrder)
            .ThenByDescending(row => row.Task.BoardName).ThenByDescending(row => row.Task.Id)
        : rows.OrderBy(row => row.DueTicks).ThenBy(row => row.Rank).ThenBy(row => row.WorkspaceOrder)
            .ThenBy(row => row.Task.BoardName).ThenBy(row => row.Task.Id);

    private static IQueryable<AgendaPageRow> SeekDuePriorityAgenda(
        IQueryable<AgendaPageRow> rows,
        PagePosition position,
        int includeAnchorId,
        bool backward)
    {
        var names = JsonSerializer.Deserialize<string[]>(position.Text);

        if (names is not { Length: 2 })
        {
            throw new CollectionPageException("paging_cursor_invalid", "The agenda cursor is invalid.");
        }

        return backward ? BeforeDuePriorityAgenda(rows, position, names[0], names[1])
            : AfterDuePriorityAgenda(rows, position, includeAnchorId, names[0], names[1]);
    }

    private static IQueryable<AgendaPageRow> BeforeDuePriorityAgenda(
        IQueryable<AgendaPageRow> rows,
        PagePosition before,
        string workspace,
        string board) => rows.Where(row => row.DueTicks < before.Order ||
            row.DueTicks == before.Order && row.Rank < before.ParentId ||
            row.DueTicks == before.Order && row.Rank == before.ParentId && string.Compare(row.WorkspaceOrder, workspace) < 0 ||
            row.DueTicks == before.Order && row.Rank == before.ParentId && row.WorkspaceOrder == workspace && string.Compare(row.Task.BoardName, board) < 0 ||
            row.DueTicks == before.Order && row.Rank == before.ParentId && row.WorkspaceOrder == workspace && row.Task.BoardName == board && row.Task.Id < before.Id);

    private static IQueryable<AgendaPageRow> AfterDuePriorityAgenda(
        IQueryable<AgendaPageRow> rows,
        PagePosition after,
        int includeAnchorId,
        string workspace,
        string board) => rows.Where(row => row.Task.Id == includeAnchorId || row.DueTicks > after.Order ||
            row.DueTicks == after.Order && row.Rank > after.ParentId ||
            row.DueTicks == after.Order && row.Rank == after.ParentId && string.Compare(row.WorkspaceOrder, workspace) > 0 ||
            row.DueTicks == after.Order && row.Rank == after.ParentId && row.WorkspaceOrder == workspace && string.Compare(row.Task.BoardName, board) > 0 ||
            row.DueTicks == after.Order && row.Rank == after.ParentId && row.WorkspaceOrder == workspace && row.Task.BoardName == board && row.Task.Id > after.Id);

    private sealed class AgendaPageRow
    {
        public required AgendaTaskDto Task
        {
            get; init;
        }
        public int Rank
        {
            get; init;
        }
        public long DueTicks
        {
            get; init;
        }
        public required string WorkspaceOrder
        {
            get; init;
        }
        public required string TitleOrder
        {
            get; init;
        }
    }
}
