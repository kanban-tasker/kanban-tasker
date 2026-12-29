using KanbanTasker.Shared.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Application.Agenda;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.WinUI.Services.Agenda;

public sealed class LocalAgendaService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IWorkspaceSelectionService workspaceSelectionService) : KanbanTasker.Shared.Services.IAgendaService
{
    private int[]? _capturedWorkspaceIds;
    private int? _capturedCurrentWorkspace;

    public KanbanTasker.Shared.Services.IAgendaService CaptureScope()
    {
        if (!workspaceSelectionService.IsLoaded)
            throw new InvalidOperationException("Initialize local workspaces before capturing an agenda snapshot.");

        return new LocalAgendaService(dbContextFactory, workspaceSelectionService)
        {
            _capturedWorkspaceIds = workspaceSelectionService.Workspaces.Select(workspace => workspace.Id).ToArray(),
            _capturedCurrentWorkspace = workspaceSelectionService.CurrentWorkspaceId
        };
    }

    public async Task<TodayAgendaDto> GetTodayAsync(AgendaQuery query, CancellationToken cancellationToken = default)
    {
        var workspaceIds = await ResolveWorkspaceIdsAsync(query, cancellationToken);
        var dayStart = StartOfDay(query.Date ?? DateTimeOffset.Now);
        var dayEnd = dayStart.AddDays(1);
        var weekEnd = dayStart.AddDays(7);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var boards = await LoadActiveBoardsAsync(db, workspaceIds, cancellationToken);
        var lists = await LoadActiveListsAsync(db, workspaceIds, cancellationToken);
        var tasks = await LoadTaskDtosAsync(db, boards, includeArchived: false, cancellationToken);
        var listItems = await LoadListItemDtosAsync(db, lists, cancellationToken);

        return new TodayAgendaDto
        {
            DueToday = tasks
                .Where(task => InDueRange(task, dayStart, dayEnd))
                .OrderBy(task => task.DueAt)
                .ThenBy(task => task.BoardName)
                .ToList(),
            Overdue = tasks
                .Where(task => CompareDue(task, dayStart) < 0)
                .OrderBy(task => task.DueAt)
                .ThenBy(task => task.BoardName)
                .ToList(),
            Upcoming = tasks
                .Where(task => CompareDue(task, dayEnd) >= 0 && CompareDue(task, weekEnd) <= 0)
                .OrderBy(task => task.DueAt)
                .ThenBy(task => task.BoardName)
                .Take(8)
                .ToList(),
            HighPriority = tasks
                .Where(task => task.ColorKey is "Critical" or "High")
                .OrderBy(task => PriorityRank(task.ColorKey))
                .ThenBy(task => task.DueAt ?? DateTimeOffset.MaxValue)
                .ThenBy(task => task.BoardName)
                .Take(8)
                .ToList(),
            ListItemsDueToday = listItems
                .Where(item => item.DueAt >= dayStart && item.DueAt < dayEnd)
                .OrderBy(item => item.DueAt)
                .ThenBy(item => item.ListName)
                .Take(8)
                .ToList()
        };
    }

    public async Task<MyPlateAgendaDto> GetMyPlateAsync(AgendaQuery query, CancellationToken cancellationToken = default)
    {
        var workspaceIds = await ResolveWorkspaceIdsAsync(query, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var boards = await LoadActiveBoardsAsync(db, workspaceIds, cancellationToken);
        var tasks = await LoadTaskDtosAsync(db, boards, query.IncludeArchived, cancellationToken);

        if (!string.IsNullOrWhiteSpace(query.Query))
        {
            var text = query.Query.Trim();
            tasks = tasks
                .Where(task =>
                    task.Title.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                    task.Description.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                    task.Tags.Contains(text, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (!string.IsNullOrWhiteSpace(query.Priority) && !query.Priority.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            tasks = tasks.Where(task => task.ColorKey == query.Priority).ToList();
        }

        return new MyPlateAgendaDto
        {
            Boards = boards
                .OrderBy(board => board.Name)
                .Select(board => board.ToBoardDto())
                .ToList(),
            Tasks = tasks
                .OrderBy(task => PriorityRank(task.ColorKey))
                .ThenBy(task => task.DueAt ?? DateTimeOffset.MaxValue)
                .ThenBy(task => task.Title)
                .ToList()
        };
    }

    private static int PriorityRank(string? priority) => priority switch
    {
        "Critical" => 0,
        "High" => 1,
        "Medium" => 2,
        "Low" => 3,
        "None" => 4,
        _ => 5
    };

    public async Task<CalendarAgendaDto> GetCalendarAsync(AgendaQuery query, CancellationToken cancellationToken = default)
    {
        var workspaceIds = await ResolveWorkspaceIdsAsync(query, cancellationToken);
        var from = query.From ?? StartOfDay(DateTimeOffset.Now);
        var to = query.To ?? from.AddDays(42);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var boards = await LoadActiveBoardsAsync(db, workspaceIds, cancellationToken);
        var tasks = await LoadTaskDtosAsync(db, boards, includeArchived: false, cancellationToken);

        return new CalendarAgendaDto
        {
            Tasks = tasks
                .Where(task => InDueRange(task, from, to))
                .OrderBy(task => task.DueAt)
                .ThenBy(task => task.WorkspaceName)
                .ThenBy(task => task.BoardName)
                .ToList()
        };
    }

    public async Task<ScheduleAgendaDto> GetScheduleAsync(AgendaQuery query, CancellationToken cancellationToken = default)
    {
        var workspaceIds = await ResolveWorkspaceIdsAsync(query, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var boards = await LoadActiveBoardsAsync(db, workspaceIds, cancellationToken);
        var databaseQuery = ExpandScheduleDatabaseRange(query);
        var tasks = await LoadTaskDtosAsync(db, boards, includeArchived: databaseQuery.IncludeArchived, databaseQuery, cancellationToken);
        var displayOffset = ScheduleDisplayOffset(query);
        var displayTasks = query.TimeZoneId is null
            ? tasks.Select(task => ToDisplayOffset(task, displayOffset)).ToList()
            : tasks;
        return ScheduleOccurrenceBuilder.Build(displayTasks, query);
    }

    private async Task<int[]> ResolveWorkspaceIdsAsync(AgendaQuery query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_capturedWorkspaceIds is not null)
        {
            if (query.Scope == AgendaScope.All) return _capturedWorkspaceIds;
            var captured = query.WorkspaceId ?? _capturedCurrentWorkspace;
            return captured is > 0 ? [captured.Value] : [];
        }
        await workspaceSelectionService.InitializeAsync();
        if (query.Scope == AgendaScope.All)
        {
            return workspaceSelectionService.Workspaces.Select(workspace => workspace.Id).ToArray();
        }

        var workspaceId = query.WorkspaceId ?? workspaceSelectionService.CurrentWorkspaceId;
        return workspaceId is > 0 ? [workspaceId.Value] : [];
    }

    private static async Task<List<BoardAgendaInfo>> LoadActiveBoardsAsync(KanbanDbContext db, IReadOnlyCollection<int> workspaceIds, CancellationToken cancellationToken)
    {
        var workspaceSet = workspaceIds.ToHashSet();
        var workspaces = await db.Workspaces.AsNoTracking().ToListAsync(cancellationToken);
        var activeWorkspaces = workspaces
            .Where(workspace => workspaceSet.Contains(workspace.Id) && workspace.ArchivedAt == null)
            .ToDictionary(workspace => workspace.Id, workspace => workspace.Name);

        var boards = await db.Boards.AsNoTracking()
            .Where(board => board.ArchivedAt == null)
            .ToListAsync(cancellationToken);

        return boards
            .Where(board => board.WorkspaceId is { } workspaceId && activeWorkspaces.ContainsKey(workspaceId))
            .Select(board => new BoardAgendaInfo(
                board.Id,
                board.WorkspaceId!.Value,
                activeWorkspaces[board.WorkspaceId.Value],
                board.Name,
                board.Notes,
                board.CreatedAt,
                board.ArchivedAt))
            .ToList();
    }

    private static async Task<List<ListAgendaInfo>> LoadActiveListsAsync(KanbanDbContext db, IReadOnlyCollection<int> workspaceIds, CancellationToken cancellationToken)
    {
        var workspaceSet = workspaceIds.ToHashSet();
        var workspaces = await db.Workspaces.AsNoTracking().ToListAsync(cancellationToken);
        var activeWorkspaces = workspaces
            .Where(workspace => workspaceSet.Contains(workspace.Id) && workspace.ArchivedAt == null)
            .ToDictionary(workspace => workspace.Id, workspace => workspace.Name);

        var lists = await db.Lists.AsNoTracking()
            .Where(list => list.ArchivedAt == null)
            .ToListAsync(cancellationToken);

        return lists
            .Where(list => list.WorkspaceId is { } workspaceId && activeWorkspaces.ContainsKey(workspaceId))
            .Select(list => new ListAgendaInfo(
                list.Id,
                list.WorkspaceId!.Value,
                activeWorkspaces[list.WorkspaceId.Value],
                list.Name,
                list.Notes,
                list.ColorHex,
                list.IconKey,
                list.SortOrder,
                list.CreatedAt,
                list.UpdatedAt,
                list.ArchivedAt))
            .ToList();
    }

    private static async Task<List<AgendaTaskDto>> LoadTaskDtosAsync(
        KanbanDbContext db,
        IReadOnlyCollection<BoardAgendaInfo> boards,
        bool includeArchived,
        CancellationToken cancellationToken) =>
        await LoadTaskDtosAsync(db, boards, includeArchived, query: null, cancellationToken);

    private static async Task<List<AgendaTaskDto>> LoadTaskDtosAsync(
        KanbanDbContext db,
        IReadOnlyCollection<BoardAgendaInfo> boards,
        bool includeArchived,
        AgendaQuery? query,
        CancellationToken cancellationToken)
    {
        var boardLookup = boards.ToDictionary(board => board.Id);
        var boardIds = boardLookup.Keys.ToList();
        var taskQuery = db.Tasks.AsNoTracking()
            .Where(task => boardIds.Contains(task.BoardId))
            .Where(task => includeArchived || !task.IsArchived);

        if (query != null)
        {
            if (query.BoardId is { } boardId && boardId > 0)
            {
                taskQuery = taskQuery.Where(task => task.BoardId == boardId);
            }

            if (!string.IsNullOrWhiteSpace(query.ColumnName) && !query.ColumnName.Equals("All", StringComparison.OrdinalIgnoreCase))
            {
                taskQuery = taskQuery.Where(task => task.Category == query.ColumnName);
            }

            if (!string.IsNullOrWhiteSpace(query.Priority) && !query.Priority.Equals("All", StringComparison.OrdinalIgnoreCase))
            {
                taskQuery = taskQuery.Where(task => task.ColorKey == query.Priority);
            }

            if (!string.IsNullOrWhiteSpace(query.Tag))
            {
                taskQuery = taskQuery.Where(task => task.Tags.Contains(query.Tag.Trim()));
            }

            if (!string.IsNullOrWhiteSpace(query.Query))
            {
                var text = query.Query.Trim();
                taskQuery = taskQuery.Where(task =>
                    task.Title.Contains(text)
                    || task.Description.Contains(text)
                    || task.Tags.Contains(text)
                    || task.Category.Contains(text));
            }

            if (query.ExcludeCompleted)
            {
                taskQuery = taskQuery.Where(task => task.FinishedAt == null);
            }

            var from = query.From ?? query.Date ?? DateTimeOffset.MinValue;
            var to = query.To ?? from.AddDays(7);
            if (to > from && !IsSqliteProvider(db))
            {
                taskQuery = query.DisplayMode switch
                {
                    ScheduleDisplayMode.DueTasks => taskQuery.Where(task =>
                        (task.DueAt != null && task.DueAt >= from && task.DueAt < to)
                        || task.RecurrenceKind != "None"),
                    ScheduleDisplayMode.Starts => taskQuery.Where(task =>
                        (task.StartAt != null && task.StartAt >= from && task.StartAt < to)
                        || task.RecurrenceKind != "None"),
                    ScheduleDisplayMode.WorkBlocks => taskQuery.Where(task =>
                        (task.StartAt != null && task.EndAt != null && task.EndAt > from && task.StartAt < to)
                        || task.RecurrenceKind != "None"),
                    _ => taskQuery.Where(task =>
                        (task.DueAt != null && task.DueAt >= from && task.DueAt < to)
                        || (task.StartAt != null && task.StartAt >= from && task.StartAt < to)
                        || (task.StartAt != null && task.EndAt != null && task.EndAt > from && task.StartAt < to)
                        || task.RecurrenceKind != "None")
                };
            }
        }

        var tasks = await taskQuery.Select(task => new { Task = task, Total = task.Steps.Count,
            Completed = task.Steps.Count(step => step.IsComplete) }).ToListAsync(cancellationToken);

        var result = tasks
            .Select(row => { var task = ToTaskDto(row.Task, boardLookup[row.Task.BoardId]);
                task.ChecklistCount = row.Total; task.CompletedChecklistCount = row.Completed; return task; })
            .ToList();
        var display = await KanbanTasker.DataAccess.Queries.TagDisplayProjection.ReadRowsAsync(db, 0, result.Cast<object>().ToArray(), cancellationToken);
        foreach (var task in result) task.TagDisplay = KanbanTasker.DataAccess.Queries.TagDisplayProjection.Select(display, task.WorkspaceId, task.Tags);
        return result;
    }

    private static bool IsSqliteProvider(KanbanDbContext db) =>
        db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;

    private static async Task<List<AgendaListItemDto>> LoadListItemDtosAsync(KanbanDbContext db, IReadOnlyCollection<ListAgendaInfo> lists, CancellationToken cancellationToken)
    {
        var listLookup = lists.ToDictionary(list => list.Id);
        var items = await db.ListItems.AsNoTracking()
            .Where(item => !item.IsCompleted && item.ArchivedAt == null)
            .ToListAsync(cancellationToken);

        return items
            .Where(item => item.DueAt != null && listLookup.ContainsKey(item.ListId))
            .Select(item => ToListItemDto(item, listLookup[item.ListId]))
            .ToList();
    }

    private static AgendaTaskDto ToTaskDto(TaskEntity task, BoardAgendaInfo board) => new()
    {
        Id = task.Id,
        BoardId = task.BoardId,
        WorkspaceId = board.WorkspaceId,
        WorkspaceName = board.WorkspaceName,
        BoardName = board.Name,
        ColumnName = task.Category,
        CreatedAt = task.CreatedAt,
        UpdatedAt = task.UpdatedAt,
        StartAt = task.StartAt,
        DueAt = task.DueAt,
        EndAt = task.EndAt,
        FinishedAt = task.FinishedAt,
        ArchivedAt = task.ArchivedAt,
        DateCreated = task.CreatedAt?.ToString("O") ?? string.Empty,
        DueDate = task.DueAt?.ToString("d") ?? string.Empty,
        StartDate = task.StartAt?.ToString("d") ?? string.Empty,
        FinishDate = task.EndAt?.ToString("d") ?? string.Empty,
        TimeDue = task.DueAt?.ToString("HH:mm") ?? string.Empty,
        ReminderOffsetMinutes = task.ReminderOffsetMinutes,
        Title = task.Title,
        Description = task.Description,
        Category = task.Category,
        PositionKey = task.PositionKey,
        ColorKey = task.ColorKey,
        Tags = task.Tags,
        IsArchived = task.IsArchived,
        IsTitleCollapsed = task.IsTitleCollapsed,
        RecurrenceKind = task.RecurrenceKind,
        RecurrenceBehavior = task.RecurrenceBehavior,
        RecurrenceInterval = task.RecurrenceInterval,
        RecurrenceTargetColumn = task.RecurrenceTargetColumn,
        RecurrenceSourceTaskId = task.RecurrenceSourceTaskId
    };

    private static TimeSpan ScheduleDisplayOffset(AgendaQuery query) =>
        (query.From ?? query.Date ?? query.To ?? DateTimeOffset.Now).Offset;

    private static AgendaQuery ExpandScheduleDatabaseRange(AgendaQuery query) => new()
    {
        Scope = query.Scope,
        WorkspaceId = query.WorkspaceId,
        BoardId = query.BoardId,
        Date = query.Date,
        From = query.From?.AddDays(-1),
        To = query.To?.AddDays(1),
        Query = query.Query,
        Priority = query.Priority,
        ColumnName = query.ColumnName,
        Tag = query.Tag,
        DisplayMode = query.DisplayMode,
        IncludeArchived = query.IncludeArchived,
        ExcludeCompleted = query.ExcludeCompleted
    };

    private static AgendaTaskDto ToDisplayOffset(AgendaTaskDto task, TimeSpan offset) => new()
    {
        Id = task.Id,
        BoardId = task.BoardId,
        WorkspaceId = task.WorkspaceId,
        WorkspaceName = task.WorkspaceName,
        BoardName = task.BoardName,
        ColumnName = task.ColumnName,
        ChecklistCount = task.ChecklistCount,
        CompletedChecklistCount = task.CompletedChecklistCount,
        TagDisplay = task.TagDisplay,
        CreatedAt = ToOffset(task.CreatedAt, offset),
        UpdatedAt = ToOffset(task.UpdatedAt, offset),
        StartAt = ToOffset(task.StartAt, offset),
        DueAt = ToDueDisplayOffset(task, offset),
        EndAt = ToOffset(task.EndAt, offset),
        FinishedAt = ToOffset(task.FinishedAt, offset),
        ArchivedAt = ToOffset(task.ArchivedAt, offset),
        DateCreated = task.DateCreated,
        DueDate = task.DueDate,
        StartDate = task.StartDate,
        FinishDate = task.FinishDate,
        TimeDue = task.TimeDue,
        ReminderTime = task.ReminderTime,
        ReminderOffsetMinutes = task.ReminderOffsetMinutes,
        Title = task.Title,
        Description = task.Description,
        Category = task.Category,
        PositionKey = task.PositionKey,
        ColorKey = task.ColorKey,
        Tags = task.Tags,
        IsArchived = task.IsArchived,
        IsTitleCollapsed = task.IsTitleCollapsed,
        RecurrenceKind = task.RecurrenceKind,
        RecurrenceBehavior = task.RecurrenceBehavior,
        RecurrenceInterval = task.RecurrenceInterval,
        RecurrenceTargetColumn = task.RecurrenceTargetColumn,
        RecurrenceSourceTaskId = task.RecurrenceSourceTaskId
    };

    private static DateTimeOffset? ToOffset(DateTimeOffset? value, TimeSpan offset) =>
        value?.ToOffset(offset);

    private static bool InDueRange(AgendaTaskDto task, DateTimeOffset from, DateTimeOffset to) =>
        CompareDue(task, from) >= 0 && CompareDue(task, to) < 0;

    private static int? CompareDue(AgendaTaskDto task, DateTimeOffset boundary)
    {
        if (task.DueAt is not { } due) return null;
        // Floating dates compare to the wall clock at each boundary, including
        // ranges spanning a DST change. Timed tasks compare the original instants.
        return IsUtcMidnightDateOnlyDue(task, due.ToUniversalTime())
            ? due.UtcTicks.CompareTo(boundary.Ticks)
            : due.CompareTo(boundary);
    }

    private static DateTimeOffset? ToDueDisplayOffset(AgendaTaskDto task, TimeSpan offset)
    {
        if (task.DueAt is not { } dueAt)
        {
            return null;
        }

        if (IsUtcMidnightDateOnlyDue(task, dueAt))
        {
            return new DateTimeOffset(dueAt.Year, dueAt.Month, dueAt.Day, 0, 0, 0, offset);
        }

        return dueAt.ToOffset(offset);
    }

    private static bool IsUtcMidnightDateOnlyDue(AgendaTaskDto task, DateTimeOffset dueAt) =>
        task.StartAt is null
        && task.EndAt is null
        && dueAt.Offset == TimeSpan.Zero
        && dueAt.TimeOfDay == TimeSpan.Zero;

    private static AgendaListItemDto ToListItemDto(TaskListItemEntity item, ListAgendaInfo list) => new()
    {
        Id = item.Id,
        ListId = item.ListId,
        WorkspaceId = list.WorkspaceId,
        WorkspaceName = list.WorkspaceName,
        ListName = list.Name,
        Title = item.Title,
        Notes = item.Notes,
        Tags = item.Tags,
        IsCompleted = item.IsCompleted,
        SortOrder = item.SortOrder,
        DueAt = item.DueAt,
        CompletedAt = item.CompletedAt,
        CreatedAt = item.CreatedAt,
        UpdatedAt = item.UpdatedAt,
        ArchivedAt = item.ArchivedAt,
        RecurrenceKind = item.RecurrenceKind,
        RecurrenceInterval = item.RecurrenceInterval,
        RecurrenceSourceItemId = item.RecurrenceSourceItemId,
        List = list.ToListDto()
    };

    private static DateTimeOffset StartOfDay(DateTimeOffset value) => new(value.Year, value.Month, value.Day, 0, 0, 0, value.Offset);

    private sealed record BoardAgendaInfo(int Id, int WorkspaceId, string WorkspaceName, string Name, string Notes, DateTimeOffset CreatedAt, DateTimeOffset? ArchivedAt)
    {
        public BoardDto ToBoardDto() => new()
        {
            Id = Id,
            WorkspaceId = WorkspaceId,
            Name = Name,
            Notes = Notes,
            CreatedAt = CreatedAt,
            ArchivedAt = ArchivedAt
        };
    }

    private sealed record ListAgendaInfo(
        int Id,
        int WorkspaceId,
        string WorkspaceName,
        string Name,
        string Notes,
        string ColorHex,
        string IconKey,
        int SortOrder,
        DateTimeOffset CreatedAt,
        DateTimeOffset? UpdatedAt,
        DateTimeOffset? ArchivedAt)
    {
        public TaskListDto ToListDto() => new()
        {
            Id = Id,
            WorkspaceId = WorkspaceId,
            Name = Name,
            Notes = Notes,
            ColorHex = ColorHex,
            IconKey = IconKey,
            SortOrder = SortOrder,
            CreatedAt = CreatedAt,
            UpdatedAt = UpdatedAt,
            ArchivedAt = ArchivedAt
        };
    }
}
