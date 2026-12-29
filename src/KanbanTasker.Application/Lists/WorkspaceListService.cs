using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Application.Lists;

public sealed partial class WorkspaceListService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IWorkspaceProvisioningService workspaceProvisioningService,
    global::KanbanTasker.Application.Billing.IBillingFeatureGate billingFeatureGate) : IWorkspaceListService
{
    private int? _activeWorkspaceId;

    private static readonly string[] DefaultTagColors =
    [
        "#0C66E4", "#22A06B", "#F5CD47", "#FEA362", "#F87168",
        "#9F8FEF", "#579DFF", "#60C6D2", "#94C748", "#E774BB"
    ];

    public Task<IReadOnlyList<TaskListDto>> GetListsAsync(int workspaceId, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => GetListsAsync(cancellationToken));

    public Task<TaskListDto?> GetListAsync(int workspaceId, int listId, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => GetListAsync(listId, cancellationToken));

    public Task<TaskListDto> SaveListAsync(int workspaceId, TaskListDto list, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => SaveListAsync(list, cancellationToken));

    public Task ArchiveListAsync(int workspaceId, int listId, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => ArchiveListAsync(listId, cancellationToken));

    public Task<IReadOnlyList<TaskListItemDto>> GetItemsAsync(int workspaceId, int listId, TaskListItemSearchOptions options, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => GetItemsAsync(listId, options, cancellationToken));

    public Task<TaskListItemDto?> GetItemAsync(int workspaceId, int listId, int itemId, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => GetItemAsync(listId, itemId, cancellationToken));

    public Task<TaskListItemDto> SaveItemAsync(int workspaceId, int listId, TaskListItemDto item, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => SaveItemAsync(listId, item, cancellationToken));

    public Task ArchiveItemAsync(int workspaceId, int listId, int itemId, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => ArchiveItemAsync(listId, itemId, cancellationToken));

    public Task<TaskListItemDto> ToggleItemAsync(int workspaceId, int listId, int itemId, bool isCompleted, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => ToggleItemAsync(listId, itemId, isCompleted, cancellationToken));

    public Task ReorderItemsAsync(int workspaceId, int listId, IReadOnlyList<int> orderedItemIds, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => ReorderItemsAsync(listId, orderedItemIds, cancellationToken));

    public Task<TaskDto> ConvertItemToTaskAsync(int workspaceId, int listId, int itemId, int boardId, string? columnName, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => ConvertItemToTaskAsync(listId, itemId, boardId, columnName, cancellationToken));

    public Task<TaskListItemDto> ConvertTaskToItemAsync(int workspaceId, int listId, int taskId, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => ConvertTaskToItemAsync(listId, taskId, cancellationToken));

    public async Task<IReadOnlyList<TaskListDto>> GetListsAsync(CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var lists = await db.Lists.AsNoTracking()
            .Include(list => list.Items.Where(item => item.ArchivedAt == null))
            .Where(list => list.WorkspaceId == session.WorkspaceId && list.ArchivedAt == null)
            .OrderBy(list => list.SortOrder)
            .ThenBy(list => list.Name)
            .ToListAsync(cancellationToken);
        return lists.Select(list => list.ToDto(true)).ToList();
    }

    public async Task<TaskListDto?> GetListAsync(int listId, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var list = await db.Lists.AsNoTracking()
            .Include(item => item.Items.Where(listItem => listItem.ArchivedAt == null))
            .SingleOrDefaultAsync(item => item.Id == listId && item.WorkspaceId == session.WorkspaceId && item.ArchivedAt == null, cancellationToken);
        return list?.ToDto();
    }

    public async Task<TaskListDto> SaveListAsync(TaskListDto list, CancellationToken cancellationToken = default)
    {
        if (list.AppendToEnd && list.Id != 0)
            throw new WorkspaceListException("list_append_requires_create", "Append ordering is only supported when creating a list.");
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        // This context saves once; every failure exits and rolls back the entire owned transaction.
        db.Database.AutoSavepointsEnabled = false;
        await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        var normalized = NormalizeName(list.Name);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            throw new WorkspaceListException(WorkspaceListException.ListNameRequired, "List name is required.");
        }

        var entity = list.Id == 0 ? null : await db.Lists.SingleAsync(
            item => item.Id == list.Id && item.WorkspaceId == session.WorkspaceId, cancellationToken);
        var requiresNameValidation = entity == null || entity.NormalizedName != normalized ||
                                     entity.ArchivedAt != null || list.ArchivedAt != null;
        var duplicateExists = requiresNameValidation && await db.Lists.AnyAsync(
            item => item.WorkspaceId == session.WorkspaceId &&
                    item.NormalizedName == normalized &&
                    item.Id != list.Id &&
                    item.ArchivedAt == null,
            cancellationToken);
        if (duplicateExists)
        {
            throw new WorkspaceListException(WorkspaceListException.ListNameConflict, "A list with that name already exists.");
        }

        if (entity == null)
        {
            await EnsureListCreationAllowedAsync(db, transaction.ProfileIds, cancellationToken);
            entity = new TaskListEntity
            {
                WorkspaceId = session.WorkspaceId,
                CreatedAt = DateTimeOffset.UtcNow,
                SortOrder = await db.Lists.CountAsync(item => item.WorkspaceId == session.WorkspaceId && item.ArchivedAt == null, cancellationToken)
            };
            db.Lists.Add(entity);
        }
        ApplyList(entity, list);
        if (list.AppendToEnd)
        {
            var lastPosition = await db.Lists.Where(item => item.WorkspaceId == session.WorkspaceId)
                .MaxAsync(item => (int?)item.SortOrder, cancellationToken);
            if (lastPosition == int.MaxValue)
                throw new WorkspaceListException("list_order_exhausted", "The workspace list order requires maintenance before another list can be appended.");
            entity.SortOrder = Math.Max(0, (lastPosition ?? -1) + 1);
        }
        if (db.Entry(entity).Property(row => row.ArchivedAt).OriginalValue != null && entity.ArchivedAt == null)
            await EnsureListCreationAllowedAsync(db, transaction.ProfileIds, cancellationToken);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsListNameConflict(ex))
        {
            throw new WorkspaceListException(WorkspaceListException.ListNameConflict, "A list with that name already exists.");
        }

        return entity.ToDto(includeItems: false);
    }

    public async Task ArchiveListAsync(int listId, CancellationToken cancellationToken = default)
    {
        var list = await GetOwnedListForWriteAsync(listId, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        list.Entity.ArchivedAt = now;
        foreach (var item in await list.Context.ListItems.Where(item => item.ListId == listId).ToListAsync(cancellationToken))
        {
            item.ArchivedAt ??= now;
        }

        await list.Context.SaveChangesAsync(cancellationToken);
        await list.Context.DisposeAsync();
    }

    public async Task<IReadOnlyList<TaskListItemDto>> GetItemsAsync(int listId, TaskListItemSearchOptions options, CancellationToken cancellationToken = default)
    {
        await EnsureListAsync(listId, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = db.ListItems.AsNoTracking().Where(item => item.ListId == listId);
        query = ApplyNonTemporalFilters(query, options);
        if (!db.Database.IsSqlite())
        {
            query = ApplyDueAtRange(query, options.From, options.To);
        }

        var items = await query.OrderBy(item => item.SortOrder).ThenBy(item => item.Id).ToListAsync(cancellationToken);
        if (db.Database.IsSqlite() && DateTimeOffsetRange.HasBounds(options.From, options.To))
        {
            items = items
                .Where(item => DateTimeOffsetRange.ContainsNullable(item.DueAt, options.From, options.To))
                .ToList();
        }

        return items.Select(item => item.ToDto()).ToList();
    }

    public async Task<TaskListItemDto?> GetItemAsync(int listId, int itemId, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await EnsureListAsync(listId, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var item = await db.ListItems.AsNoTracking()
            .Include(listItem => listItem.List)
            .SingleOrDefaultAsync(listItem => listItem.Id == itemId && listItem.ListId == listId && listItem.ArchivedAt == null, cancellationToken);
        return item == null ? null : await TagDisplayProjection.PopulateAsync(db, session.WorkspaceId, item.ToDto(), cancellationToken);
    }

    public async Task<TaskListItemDto> SaveItemAsync(int listId, TaskListItemDto item, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await EnsureListAsync(listId, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        TaskListItemEntity entity;
        if (item.Id == 0)
        {
            await EnsureListItemCreationAllowedAsync(db, transaction.ProfileIds, cancellationToken);
            entity = new TaskListItemEntity
            {
                ListId = listId,
                CreatedAt = DateTimeOffset.UtcNow,
                SortOrder = await GetNextSortOrderAsync(db, listId, cancellationToken)
            };
            db.ListItems.Add(entity);
        }
        else
        {
            entity = await db.ListItems.SingleAsync(listItem => listItem.Id == item.Id && listItem.ListId == listId, cancellationToken);
        }

        ApplyItem(entity, item, listId);
        if (db.Entry(entity).Property(row => row.ArchivedAt).OriginalValue != null && entity.ArchivedAt == null)
            await EnsureListItemCreationAllowedAsync(db, transaction.ProfileIds, cancellationToken);
        await UpsertTagNamesAsync(db, session.WorkspaceId, SplitTags(entity.Tags), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        var saved = await TagDisplayProjection.PopulateAsync(db, session.WorkspaceId, entity.ToDto(), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    public async Task ArchiveItemAsync(int listId, int itemId, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await EnsureListAsync(listId, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        var item = await db.ListItems.SingleOrDefaultAsync(listItem => listItem.Id == itemId && listItem.ListId == listId, cancellationToken);
        if (item == null)
        {
            return;
        }

        item.ArchivedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<TaskListItemDto> ToggleItemAsync(int listId, int itemId, bool isCompleted, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await EnsureListAsync(listId, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        var item = await db.ListItems.SingleAsync(listItem => listItem.Id == itemId && listItem.ListId == listId && listItem.ArchivedAt == null, cancellationToken);
        var wasCompleted = item.IsCompleted;
        item.IsCompleted = isCompleted;
        item.CompletedAt = isCompleted ? item.CompletedAt ?? DateTimeOffset.UtcNow : null;
        item.UpdatedAt = DateTimeOffset.UtcNow;

        if (isCompleted && !wasCompleted && IsRecurring(item))
        {
            await EnsureListItemCreationAllowedAsync(db, transaction.ProfileIds, cancellationToken);
            db.ListItems.Add(CreateNextRecurringItem(item, await GetNextSortOrderAsync(db, listId, cancellationToken)));
        }

        await db.SaveChangesAsync(cancellationToken);
        var toggled = await TagDisplayProjection.PopulateAsync(db, session.WorkspaceId, item.ToDto(), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return toggled;
    }

    public async Task ReorderItemsAsync(int listId, IReadOnlyList<int> orderedItemIds, CancellationToken cancellationToken = default)
    {
        var session = await GetSessionAsync(cancellationToken);
        await EnsureListAsync(listId, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        var items = await db.ListItems.Where(item => item.ListId == listId && item.ArchivedAt == null).ToListAsync(cancellationToken);
        var currentIds = items.Select(item => item.Id).ToHashSet();
        var requestedIds = orderedItemIds.ToHashSet();
        if (orderedItemIds.Count != items.Count || orderedItemIds.Count != requestedIds.Count || !currentIds.SetEquals(requestedIds))
        {
            throw new ArgumentException("Item order must include every active item for the list exactly once.", nameof(orderedItemIds));
        }

        var byId = items.ToDictionary(item => item.Id);
        for (var index = 0; index < orderedItemIds.Count; index++)
        {
            byId[orderedItemIds[index]].SortOrder = index;
            byId[orderedItemIds[index]].UpdatedAt = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public Task<TaskDto> ConvertItemToTaskAsync(int listId, int itemId, int boardId, string? columnName, CancellationToken cancellationToken = default) =>
        ConvertItemToTaskAsync(listId, itemId, new ConvertListItemToTaskRequest(boardId, columnName), cancellationToken);

    public async Task<TaskListItemDto> ConvertTaskToItemAsync(int listId, int taskId, CancellationToken cancellationToken = default)
    {
        await EnsureListAsync(listId, cancellationToken);
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        var task = await db.Tasks.AsNoTracking()
            .Include(item => item.Board)
            .SingleAsync(item => item.Id == taskId && item.Board != null && item.Board.WorkspaceId == session.WorkspaceId, cancellationToken);
        var listItem = new TaskListItemEntity
        {
            ListId = listId,
            Title = task.Title,
            Notes = task.Description,
            Tags = task.Tags,
            DueAt = task.DueAt,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            SortOrder = await GetNextSortOrderAsync(db, listId, cancellationToken),
            RecurrenceKind = task.RecurrenceKind,
            RecurrenceInterval = task.RecurrenceInterval
        };
        await EnsureListItemCreationAllowedAsync(db, transaction.ProfileIds, cancellationToken);
        db.ListItems.Add(listItem);
        await db.SaveChangesAsync(cancellationToken);
        var converted = await TagDisplayProjection.PopulateAsync(db, session.WorkspaceId, listItem.ToDto(), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return converted;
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

    private async Task EnsureListAsync(int listId, CancellationToken cancellationToken)
    {
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var exists = await db.Lists.AnyAsync(item => item.Id == listId && item.WorkspaceId == session.WorkspaceId && item.ArchivedAt == null, cancellationToken);
        if (!exists)
        {
            throw new UnauthorizedAccessException("The list was not found in the current workspace.");
        }
    }

    private async Task<OwnedList> GetOwnedListForWriteAsync(int listId, CancellationToken cancellationToken)
    {
        var session = await GetSessionAsync(cancellationToken);
        var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.Lists.SingleOrDefaultAsync(item => item.Id == listId && item.WorkspaceId == session.WorkspaceId, cancellationToken);
        if (entity == null)
        {
            await db.DisposeAsync();
            throw new UnauthorizedAccessException("The list was not found in the current workspace.");
        }

        return new OwnedList(db, entity);
    }

    private Task<WorkspaceSession> GetSessionAsync(CancellationToken cancellationToken) =>
        _activeWorkspaceId is { } workspaceId
            ? workspaceProvisioningService.GetWorkspaceAsync(workspaceId, cancellationToken)
            : workspaceProvisioningService.GetDefaultWorkspaceAsync(cancellationToken);

    private async Task EnsureListCreationAllowedAsync(
        KanbanDbContext db,
        IReadOnlyList<int> profileIds,
        CancellationToken cancellationToken)
    {
        foreach (var profileId in profileIds)
        {
            var activeListCount = await PlanUsageQueries.ActiveLists(db, profileId).CountAsync(cancellationToken);
            await billingFeatureGate.EnsureListCreationAllowedAsync(profileId.ToString(), activeListCount, cancellationToken);
        }
    }

    private async Task EnsureListItemCreationAllowedAsync(
        KanbanDbContext db,
        IReadOnlyList<int> profileIds,
        CancellationToken cancellationToken)
    {
        foreach (var profileId in profileIds)
        {
            var activeListItemCount = await PlanUsageQueries.ActiveListItems(db, profileId).CountAsync(cancellationToken);
            await billingFeatureGate.EnsureListItemCreationAllowedAsync(profileId.ToString(), activeListItemCount, cancellationToken);
        }
    }

    private async Task EnsureTaskCreationAllowedAsync(
        KanbanDbContext db,
        IReadOnlyList<int> profileIds,
        CancellationToken cancellationToken)
    {
        foreach (var profileId in profileIds)
        {
            var activeTaskCount = await PlanUsageQueries.ActiveTasks(db, profileId).CountAsync(cancellationToken);
            await billingFeatureGate.EnsureTaskCreationAllowedAsync(profileId.ToString(), activeTaskCount, cancellationToken);
        }
    }

    private async Task<T> WithWorkspaceAsync<T>(int workspaceId, Func<Task<T>> action)
    {
        var previous = _activeWorkspaceId;
        _activeWorkspaceId = workspaceId;
        try
        {
            return await action();
        }
        finally
        {
            _activeWorkspaceId = previous;
        }
    }

    private async Task WithWorkspaceAsync(int workspaceId, Func<Task> action)
    {
        var previous = _activeWorkspaceId;
        _activeWorkspaceId = workspaceId;
        try
        {
            await action();
        }
        finally
        {
            _activeWorkspaceId = previous;
        }
    }

    private static async Task<string> ResolveColumnAsync(KanbanDbContext db, int workspaceId,
        int boardId, string? columnName, CancellationToken cancellationToken)
    {
        var firstName = await db.Columns.AsNoTracking()
            .Where(column => column.BoardId == boardId)
            .OrderBy(column => column.Position).ThenBy(column => column.Id)
            .Select(column => column.ColumnName).FirstOrDefaultAsync(cancellationToken);
        if (firstName is null)
        {
            var columns = KanbanDatabaseInitializer.CreateDefaultColumns(boardId).Select(column => new ColumnEntity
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
            await db.SaveChangesAsync(cancellationToken);
            firstName = columns[0].ColumnName;
        }

        if (columnName is null) return firstName;
        return await TaskColumnSaveQueries.FindNameAsync(db, workspaceId, boardId, columnName, cancellationToken)
            ?? firstName;
    }

    private static void ApplyList(TaskListEntity entity, TaskListDto list)
    {
        entity.Name = NormalizeListName(list.Name);
        entity.NormalizedName = NormalizeName(entity.Name);
        entity.Notes = list.Notes?.Trim() ?? string.Empty;
        entity.ColorHex = IsValidColor(list.ColorHex) ? list.ColorHex.Trim() : "#0C66E4";
        entity.IconKey = string.IsNullOrWhiteSpace(list.IconKey) ? "List" : list.IconKey.Trim();
        entity.SortOrder = Math.Max(0, list.SortOrder);
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        entity.ArchivedAt = list.ArchivedAt;
    }

    private static void ApplyItem(TaskListItemEntity entity, TaskListItemDto item, int listId)
    {
        if (string.IsNullOrWhiteSpace(item.Title))
        {
            throw new ArgumentException("List item title is required.", nameof(item));
        }

        entity.ListId = listId;
        entity.Title = item.Title.Trim();
        entity.Notes = item.Notes?.Trim() ?? string.Empty;
        entity.Tags = item.Tags?.Trim() ?? string.Empty;
        entity.IsCompleted = item.IsCompleted;
        entity.SortOrder = item.Id == 0 ? entity.SortOrder : Math.Max(0, item.SortOrder);
        entity.DueAt = item.DueAt;
        entity.CompletedAt = item.IsCompleted ? item.CompletedAt ?? DateTimeOffset.UtcNow : null;
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        entity.ArchivedAt = item.ArchivedAt;
        entity.RecurrenceKind = string.IsNullOrWhiteSpace(item.RecurrenceKind) ? "None" : item.RecurrenceKind;
        entity.RecurrenceInterval = Math.Max(1, item.RecurrenceInterval);
        entity.RecurrenceSourceItemId = item.RecurrenceSourceItemId;
    }

    private static TaskListItemEntity CreateNextRecurringItem(TaskListItemEntity item, int sortOrder)
    {
        var nextDue = GetNextDue(item);
        return new TaskListItemEntity
        {
            ListId = item.ListId,
            Title = item.Title,
            Notes = item.Notes,
            Tags = item.Tags,
            SortOrder = sortOrder,
            DueAt = nextDue,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            RecurrenceKind = item.RecurrenceKind,
            RecurrenceInterval = item.RecurrenceInterval,
            RecurrenceSourceItemId = item.Id
        };
    }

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

    private static async Task<int> GetNextSortOrderAsync(KanbanDbContext db, int listId, CancellationToken cancellationToken)
    {
        var last = await db.ListItems.Where(item => item.ListId == listId && item.ArchivedAt == null)
            .MaxAsync(item => (int?)item.SortOrder, cancellationToken);
        if (last == int.MaxValue)
            throw new ArgumentException("The list order must be normalized before another item can be appended.");
        return (last ?? -1) + 1;
    }

    private static bool IsRecurring(TaskListItemEntity item) => !item.RecurrenceKind.Equals("None", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeListName(string name)
    {
        var normalized = string.IsNullOrWhiteSpace(name) ? string.Empty : name.Trim();
        return normalized.Length > 160 ? normalized[..160] : normalized;
    }

    private static string NormalizeName(string name) => name.Trim().ToUpperInvariant();

    private static bool IsListNameConflict(DbUpdateException exception)
    {
        var message = exception.InnerException?.Message ?? exception.Message;
        return message.Contains("IX_Lists_WorkspaceId_NormalizedName", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Lists.WorkspaceId", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Lists.NormalizedName", StringComparison.OrdinalIgnoreCase)
            || message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> SplitTags(string? tags) =>
        (tags ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase);

    private static async Task UpsertTagNamesAsync(KanbanDbContext db, int workspaceId,
        IEnumerable<string> tagNames, CancellationToken cancellationToken)
    {
        foreach (var batch in tagNames.Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase).Chunk(200))
        {
            var normalizedNames = batch.Select(NormalizeName).ToArray();
            var existing = (await db.Tags.Where(tag => tag.WorkspaceId == workspaceId && normalizedNames.Contains(tag.NormalizedName))
                .Select(tag => tag.NormalizedName).ToListAsync(cancellationToken)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            existing.UnionWith(db.Tags.Local.Where(tag => tag.WorkspaceId == workspaceId).Select(tag => tag.NormalizedName));
            foreach (var name in batch)
            {
                var normalized = NormalizeName(name);
                if (!existing.Add(normalized)) continue;
                db.Tags.Add(new TaskTagEntity
                {
                    WorkspaceId = workspaceId,
                    Name = name.Trim(),
                    NormalizedName = normalized,
                    ColorHex = DefaultColorForTag(name),
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow
                });
            }
        }
    }

    private static string DefaultColorForTag(string name)
    {
        var hash = StringComparer.OrdinalIgnoreCase.GetHashCode(name.Trim());
        return DefaultTagColors[Math.Abs(hash % DefaultTagColors.Length)];
    }

    private static bool IsValidColor(string? colorHex)
    {
        if (string.IsNullOrWhiteSpace(colorHex))
        {
            return false;
        }

        var color = colorHex.Trim();
        return color.Length == 7 && color[0] == '#' && color.Skip(1).All(Uri.IsHexDigit);
    }

    private sealed record OwnedList(KanbanDbContext Context, TaskListEntity Entity);
}
