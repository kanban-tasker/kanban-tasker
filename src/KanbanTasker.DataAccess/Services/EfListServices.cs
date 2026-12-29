using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Services;

public sealed class EfListServices(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IWorkspaceContext workspaceContext) : IListServices
{
    public IListServices ForWorkspace(int workspaceId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workspaceId);
        return new EfListServices(dbContextFactory, new FixedWorkspaceContext(workspaceId));
    }

    private sealed class FixedWorkspaceContext(int workspaceId) : IWorkspaceContext
    {
        public int? CurrentWorkspaceId => workspaceId;
    }

    public List<TaskListDto> GetLists(bool includeItems = true)
    {
        using var db = dbContextFactory.CreateDbContext();
        var workspaceId = workspaceContext.CurrentWorkspaceId;
        var query = db.Lists.AsNoTracking();
        if (includeItems)
        {
            query = query.Include(list => list.Items.Where(item => item.ArchivedAt == null));
        }

        return query
            .Where(list => list.WorkspaceId == workspaceId && list.ArchivedAt == null)
            .OrderBy(list => list.SortOrder)
            .ThenBy(list => list.Name)
            .AsEnumerable()
            .Select(list => list.ToDto(includeItems))
            .ToList();
    }

    public TaskListDto? GetList(int listId, bool includeItems = true)
    {
        using var db = dbContextFactory.CreateDbContext();
        var workspaceId = workspaceContext.CurrentWorkspaceId;
        var query = db.Lists.AsNoTracking();
        if (includeItems)
        {
            query = query.Include(list => list.Items.Where(item => item.ArchivedAt == null));
        }

        return query.SingleOrDefault(list => list.Id == listId && list.WorkspaceId == workspaceId && list.ArchivedAt == null)?.ToDto(includeItems);
    }

    public RowOpResult<TaskListDto> SaveList(TaskListDto list)
    {
        var result = ValidateList(new RowOpResult<TaskListDto>(list));
        if (!result.Success)
        {
            return result;
        }

        using var db = dbContextFactory.CreateDbContext();
        var workspaceId = workspaceContext.CurrentWorkspaceId;
        var normalizedName = list.Name.Trim().ToUpperInvariant();
        var duplicateExists = db.Lists.Any(
            item => item.WorkspaceId == workspaceId &&
                    item.NormalizedName == normalizedName &&
                    item.Id != list.Id);
        if (duplicateExists)
        {
            return new RowOpResult<TaskListDto>(list)
            {
                Success = false,
                ErrorMessage = "A list with that name already exists."
            };
        }

        TaskListEntity entity;
        if (list.Id == 0)
        {
            entity = new TaskListEntity
            {
                WorkspaceId = workspaceId,
                CreatedAt = DateTimeOffset.Now,
                SortOrder = db.Lists.Count(item => item.WorkspaceId == workspaceId && item.ArchivedAt == null)
            };
            db.Lists.Add(entity);
        }
        else
        {
            entity = db.Lists.SingleOrDefault(item => item.Id == list.Id && item.WorkspaceId == workspaceId) ?? new TaskListEntity();
            if (entity.Id == 0)
            {
                return new RowOpResult<TaskListDto>(list) { Success = false, ErrorMessage = "List not found." };
            }
        }

        ApplyList(entity, list);
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateException ex) when (IsListNameConflict(ex))
        {
            return new RowOpResult<TaskListDto>(list)
            {
                Success = false,
                ErrorMessage = "A list with that name already exists."
            };
        }

        return new RowOpResult<TaskListDto>(entity.ToDto(includeItems: false)) { Success = true };
    }

    public RowOpResult ArchiveList(int listId)
    {
        using var db = dbContextFactory.CreateDbContext();
        var workspaceId = workspaceContext.CurrentWorkspaceId;
        var list = db.Lists.Include(item => item.Items).SingleOrDefault(item => item.Id == listId && item.WorkspaceId == workspaceId);
        if (list == null)
        {
            return new RowOpResult { Success = false, ErrorMessage = "List not found." };
        }

        var now = DateTimeOffset.Now;
        list.ArchivedAt = now;
        foreach (var item in list.Items)
        {
            item.ArchivedAt ??= now;
        }

        db.SaveChanges();
        return new RowOpResult { Success = true };
    }

    public List<TaskListItemDto> GetItems(int listId, TaskListItemSearchOptions? options = null)
    {
        using var db = dbContextFactory.CreateDbContext();
        var filters = options ?? new TaskListItemSearchOptions();
        var query = db.ListItems.AsNoTracking().Where(item => item.ListId == listId);
        query = ApplyNonTemporalFilters(query, filters);
        if (!db.Database.IsSqlite())
        {
            query = ApplyDueAtRange(query, filters.From, filters.To);
        }

        var orderedItems = query.OrderBy(item => item.SortOrder).ThenBy(item => item.Id).AsEnumerable();
        if (db.Database.IsSqlite() && DateTimeOffsetRange.HasBounds(filters.From, filters.To))
        {
            orderedItems = orderedItems.Where(item =>
                DateTimeOffsetRange.ContainsNullable(item.DueAt, filters.From, filters.To));
        }

        return orderedItems.Select(item => item.ToDto()).ToList();
    }

    public TaskListItemDto? GetItem(int listId, int itemId)
    {
        using var db = dbContextFactory.CreateDbContext();
        return db.ListItems.AsNoTracking()
            .Include(item => item.List)
            .SingleOrDefault(item => item.Id == itemId && item.ListId == listId && item.ArchivedAt == null)
            ?.ToDto();
    }

    public RowOpResult<TaskListItemDto> SaveItem(TaskListItemDto item)
    {
        var result = ValidateItem(new RowOpResult<TaskListItemDto>(item));
        if (!result.Success)
        {
            return result;
        }

        using var db = dbContextFactory.CreateDbContext();
        var workspaceId = workspaceContext.CurrentWorkspaceId;
        if (!db.Lists.Any(list => list.Id == item.ListId && list.WorkspaceId == workspaceId && list.ArchivedAt == null))
        {
            return new RowOpResult<TaskListItemDto>(item) { Success = false, ErrorMessage = "List not found." };
        }

        TaskListItemEntity entity;
        if (item.Id == 0)
        {
            entity = new TaskListItemEntity
            {
                ListId = item.ListId,
                CreatedAt = DateTimeOffset.Now,
                SortOrder = db.ListItems.Count(listItem => listItem.ListId == item.ListId && listItem.ArchivedAt == null)
            };
            db.ListItems.Add(entity);
        }
        else
        {
            entity = db.ListItems.SingleOrDefault(listItem => listItem.Id == item.Id && listItem.ListId == item.ListId) ?? new TaskListItemEntity();
            if (entity.Id == 0)
            {
                return new RowOpResult<TaskListItemDto>(item) { Success = false, ErrorMessage = "List item not found." };
            }
        }

        ApplyItem(entity, item);
        db.SaveChanges();
        return new RowOpResult<TaskListItemDto>(entity.ToDto()) { Success = true };
    }

    public RowOpResult ArchiveItem(int listId, int itemId)
    {
        using var db = dbContextFactory.CreateDbContext();
        var item = db.ListItems.SingleOrDefault(listItem => listItem.Id == itemId && listItem.ListId == listId);
        if (item == null)
        {
            return new RowOpResult { Success = false, ErrorMessage = "List item not found." };
        }

        item.ArchivedAt = DateTimeOffset.Now;
        db.SaveChanges();
        return new RowOpResult { Success = true };
    }

    public RowOpResult<TaskListItemDto> ToggleItem(int listId, int itemId, bool isCompleted)
    {
        using var db = dbContextFactory.CreateDbContext();
        var item = db.ListItems.SingleOrDefault(listItem => listItem.Id == itemId && listItem.ListId == listId && listItem.ArchivedAt == null);
        if (item == null)
        {
            return new RowOpResult<TaskListItemDto>(new TaskListItemDto()) { Success = false, ErrorMessage = "List item not found." };
        }

        var wasCompleted = item.IsCompleted;
        item.IsCompleted = isCompleted;
        item.CompletedAt = isCompleted ? item.CompletedAt ?? DateTimeOffset.Now : null;
        item.UpdatedAt = DateTimeOffset.Now;
        if (isCompleted && !wasCompleted && IsRecurring(item))
        {
            db.ListItems.Add(CreateNextRecurringItem(item, db.ListItems.Count(listItem => listItem.ListId == listId && listItem.ArchivedAt == null)));
        }

        db.SaveChanges();
        return new RowOpResult<TaskListItemDto>(item.ToDto()) { Success = true };
    }

    public RowOpResult ReorderItems(int listId, IReadOnlyList<int> orderedItemIds)
    {
        using var db = dbContextFactory.CreateDbContext();
        var items = db.ListItems.Where(item => item.ListId == listId && item.ArchivedAt == null).ToList();
        var currentIds = items.Select(item => item.Id).ToHashSet();
        var requestedIds = orderedItemIds.ToHashSet();
        if (orderedItemIds.Count != items.Count || orderedItemIds.Count != requestedIds.Count || !currentIds.SetEquals(requestedIds))
        {
            return new RowOpResult { Success = false, ErrorMessage = "Item order must include every active item exactly once." };
        }

        var byId = items.ToDictionary(item => item.Id);
        for (var index = 0; index < orderedItemIds.Count; index++)
        {
            byId[orderedItemIds[index]].SortOrder = index;
            byId[orderedItemIds[index]].UpdatedAt = DateTimeOffset.Now;
        }

        db.SaveChanges();
        return new RowOpResult { Success = true };
    }

    public RowOpResult<TaskDto> ConvertItemToTask(int listId, int itemId, int boardId, string? columnName)
    {
        using var db = dbContextFactory.CreateDbContext();
        var workspaceId = workspaceContext.CurrentWorkspaceId;
        var item = db.ListItems.AsNoTracking().SingleOrDefault(listItem => listItem.Id == itemId && listItem.ListId == listId && listItem.ArchivedAt == null);
        var board = db.Boards.Include(entity => entity.Tasks).SingleOrDefault(entity => entity.Id == boardId && entity.WorkspaceId == workspaceId);
        if (item == null || board == null)
        {
            return new RowOpResult<TaskDto>(new TaskDto()) { Success = false, ErrorMessage = "List item or board not found." };
        }

        var column = ResolveColumn(db, boardId, columnName);
        var task = new TaskEntity
        {
            BoardId = boardId,
            Title = item.Title,
            Description = item.Notes,
            Category = column,
            PositionKey = (board.Tasks
                .Where(task => task.Category == column && !task.IsArchived)
                .OrderByDescending(task => task.PositionKey)
                .Select(task => (long?)task.PositionKey)
                .FirstOrDefault() ?? 0L) + TaskOrdering.PositionKeyStep,
            ColorKey = "None",
            Tags = item.Tags,
            CreatedAt = DateTimeOffset.Now,
            UpdatedAt = DateTimeOffset.Now,
            DueAt = item.DueAt,
            RecurrenceKind = item.RecurrenceKind,
            RecurrenceInterval = item.RecurrenceInterval,
            RecurrenceBehavior = "RegenerateOnComplete"
        };
        db.Tasks.Add(task);
        db.SaveChanges();
        return new RowOpResult<TaskDto>(task.ToDto()) { Success = true };
    }

    public RowOpResult<TaskListItemDto> ConvertTaskToItem(int listId, int taskId)
    {
        using var db = dbContextFactory.CreateDbContext();
        var workspaceId = workspaceContext.CurrentWorkspaceId;
        var task = db.Tasks.AsNoTracking().Include(item => item.Board).SingleOrDefault(item => item.Id == taskId && item.Board != null && item.Board.WorkspaceId == workspaceId);
        if (task == null || !db.Lists.Any(list => list.Id == listId && list.WorkspaceId == workspaceId && list.ArchivedAt == null))
        {
            return new RowOpResult<TaskListItemDto>(new TaskListItemDto()) { Success = false, ErrorMessage = "Task or list not found." };
        }

        var item = new TaskListItemEntity
        {
            ListId = listId,
            Title = task.Title,
            Notes = task.Description,
            Tags = task.Tags,
            DueAt = task.DueAt,
            CreatedAt = DateTimeOffset.Now,
            UpdatedAt = DateTimeOffset.Now,
            SortOrder = db.ListItems.Count(listItem => listItem.ListId == listId && listItem.ArchivedAt == null),
            RecurrenceKind = task.RecurrenceKind,
            RecurrenceInterval = task.RecurrenceInterval
        };
        db.ListItems.Add(item);
        db.SaveChanges();
        return new RowOpResult<TaskListItemDto>(item.ToDto()) { Success = true };
    }

    private static RowOpResult<TaskListDto> ValidateList(RowOpResult<TaskListDto> result)
    {
        if (string.IsNullOrWhiteSpace(result.Entity.Name))
        {
            result.Success = false;
            result.ErrorMessage = "List name is required.";
            return result;
        }

        result.Success = true;
        return result;
    }

    private static RowOpResult<TaskListItemDto> ValidateItem(RowOpResult<TaskListItemDto> result)
    {
        if (result.Entity.ListId <= 0)
        {
            result.Success = false;
            result.ErrorMessage = "List item must belong to a saved list.";
            return result;
        }

        if (string.IsNullOrWhiteSpace(result.Entity.Title))
        {
            result.Success = false;
            result.ErrorMessage = "List item title is required.";
            return result;
        }

        result.Success = true;
        return result;
    }

    private static IQueryable<TaskListItemEntity> ApplyNonTemporalFilters(
        IQueryable<TaskListItemEntity> query,
        TaskListItemSearchOptions options)
    {
        if (!options.IncludeArchived)
        {
            query = query.Where(item => item.ArchivedAt == null);
        }

        if (!options.IncludeCompleted)
        {
            query = query.Where(item => !item.IsCompleted);
        }

        if (!string.IsNullOrWhiteSpace(options.Query))
        {
            var search = options.Query.Trim();
            query = query.Where(item => item.Title.Contains(search) || item.Notes.Contains(search) || item.Tags.Contains(search));
        }

        return query;
    }

    private static IQueryable<TaskListItemEntity> ApplyDueAtRange(
        IQueryable<TaskListItemEntity> query,
        DateTimeOffset? from,
        DateTimeOffset? to)
    {
        if (from.HasValue)
        {
            var lowerBound = from.Value.ToUniversalTime();
            query = query.Where(item => item.DueAt == null || item.DueAt >= lowerBound);
        }

        if (to.HasValue)
        {
            var upperBound = to.Value.ToUniversalTime();
            query = query.Where(item => item.DueAt == null || item.DueAt <= upperBound);
        }

        return query;
    }

    private static void ApplyList(TaskListEntity entity, TaskListDto list)
    {
        entity.Name = list.Name.Trim();
        entity.NormalizedName = list.Name.Trim().ToUpperInvariant();
        entity.Notes = list.Notes?.Trim() ?? string.Empty;
        entity.ColorHex = IsValidColor(list.ColorHex) ? list.ColorHex.Trim() : "#0C66E4";
        entity.IconKey = string.IsNullOrWhiteSpace(list.IconKey) ? "List" : list.IconKey.Trim();
        entity.SortOrder = Math.Max(0, list.SortOrder);
        entity.UpdatedAt = DateTimeOffset.Now;
        entity.ArchivedAt = list.ArchivedAt;
    }

    private static bool IsListNameConflict(DbUpdateException exception)
    {
        var message = exception.InnerException?.Message ?? exception.Message;
        return message.Contains("IX_Lists_WorkspaceId_NormalizedName", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Lists.WorkspaceId", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Lists.NormalizedName", StringComparison.OrdinalIgnoreCase)
            || message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase);
    }

    private static void ApplyItem(TaskListItemEntity entity, TaskListItemDto item)
    {
        entity.ListId = item.ListId;
        entity.Title = item.Title.Trim();
        entity.Notes = item.Notes?.Trim() ?? string.Empty;
        entity.Tags = item.Tags?.Trim() ?? string.Empty;
        entity.IsCompleted = item.IsCompleted;
        entity.SortOrder = item.Id == 0 ? entity.SortOrder : Math.Max(0, item.SortOrder);
        entity.DueAt = item.DueAt;
        entity.CompletedAt = item.IsCompleted ? item.CompletedAt ?? DateTimeOffset.Now : null;
        entity.UpdatedAt = DateTimeOffset.Now;
        entity.ArchivedAt = item.ArchivedAt;
        entity.RecurrenceKind = string.IsNullOrWhiteSpace(item.RecurrenceKind) ? "None" : item.RecurrenceKind;
        entity.RecurrenceInterval = Math.Max(1, item.RecurrenceInterval);
        entity.RecurrenceSourceItemId = item.RecurrenceSourceItemId;
    }

    private static string ResolveColumn(KanbanDbContext db, int boardId, string? columnName)
    {
        var columns = db.Columns.Where(column => column.BoardId == boardId).OrderBy(column => column.Position).ToList();
        if (columns.Count == 0)
        {
            columns = KanbanDatabaseInitializer.CreateDefaultColumns(boardId).Select(column => new ColumnEntity
            {
                BoardId = column.BoardId,
                ColumnName = column.ColumnName,
                Position = column.Position,
                MaxTaskLimit = column.MaxTaskLimit,
                Width = column.Width,
                ColorHex = column.ColorHex,
                IsArchive = column.IsArchive,
                IsCompleted = column.IsCompleted,
                IsFuture = column.IsFuture
            }).ToList();
            db.Columns.AddRange(columns);
            db.SaveChanges();
        }

        return columns.FirstOrDefault(column => column.ColumnName.Equals(columnName, StringComparison.OrdinalIgnoreCase))?.ColumnName
            ?? columns.First().ColumnName;
    }

    private static TaskListItemEntity CreateNextRecurringItem(TaskListItemEntity item, int sortOrder) => new()
    {
        ListId = item.ListId,
        Title = item.Title,
        Notes = item.Notes,
        Tags = item.Tags,
        SortOrder = sortOrder,
        DueAt = GetNextDue(item),
        CreatedAt = DateTimeOffset.Now,
        UpdatedAt = DateTimeOffset.Now,
        RecurrenceKind = item.RecurrenceKind,
        RecurrenceInterval = item.RecurrenceInterval,
        RecurrenceSourceItemId = item.Id
    };

    private static DateTimeOffset? GetNextDue(TaskListItemEntity item)
    {
        if (item.DueAt == null)
        {
            return null;
        }

        var interval = Math.Max(1, item.RecurrenceInterval);
        return item.RecurrenceKind switch
        {
            "Daily" => item.DueAt.Value.AddDays(interval),
            "Weekly" => item.DueAt.Value.AddDays(7 * interval),
            "Monthly" => item.DueAt.Value.AddMonths(interval),
            _ => item.DueAt
        };
    }

    private static bool IsRecurring(TaskListItemEntity item) => !item.RecurrenceKind.Equals("None", StringComparison.OrdinalIgnoreCase);

    private static bool IsValidColor(string? colorHex)
    {
        if (string.IsNullOrWhiteSpace(colorHex))
        {
            return false;
        }

        var color = colorHex.Trim();
        return color.Length == 7 && color[0] == '#' && color.Skip(1).All(Uri.IsHexDigit);
    }
}
