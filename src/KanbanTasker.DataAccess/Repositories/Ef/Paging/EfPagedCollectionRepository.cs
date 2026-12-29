using System.Globalization;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository(IDbContextFactory<KanbanDbContext> factory) : IPagedCollectionRepository
{
    public Task<CollectionPageResult<WorkspaceDto>> ReadWorkspacesAsync(
        CollectionPageRead read,
        bool includeArchived,
        CancellationToken cancellationToken,
        DiscoveryPageFilters? filters = null,
        int? anchorWorkspaceId = null,
        int? beforeWorkspaceId = null,
        bool ownerOnly = false) =>
        ReadAsync(read, async db =>
        {
            var query = db.WorkspaceMembers.AsNoTracking().Where(member =>
                member.UserProfileId == read.AccountId && member.Workspace != null &&
                member.Workspace.DeletionToken == null && (!ownerOnly || member.Role == "Owner"));

            var activeStates = query.Select(member => member.Workspace!.ArchivedAt == null);
            var archive = filters?.Archive ?? (includeArchived ? "all" : "active");

            if (archive == "active")
            {
                query = query.Where(member => member.Workspace!.ArchivedAt == null);
            }

            if (archive == "archived")
            {
                query = query.Where(member => member.Workspace!.ArchivedAt != null);
            }

            var collation = PagingTextCollation(db);

            if (!string.IsNullOrEmpty(filters?.Query))
            {
                query = query.Where(member =>
                    EF.Functions.Collate(PagingTextFunctions.Fold(member.Workspace!.Name), collation).Contains(PagingTextFunctions.Fold(filters.Query)) ||
                    EF.Functions.Collate(PagingTextFunctions.Fold(member.Workspace.Description), collation).Contains(PagingTextFunctions.Fold(filters.Query)));
            }

            var (count, totals) = await ReadDiscoveryCountsAsync(read, activeStates, query, archive, filters?.Query, cancellationToken);
            if (count == 0 && anchorWorkspaceId is null && beforeWorkspaceId is null)
            {
                return EmptyFirstPage<WorkspaceDto>(totals);
            }

            var position = read.After;
            var inclusive = position is null && anchorWorkspaceId.HasValue;

            if (position is null && (anchorWorkspaceId ?? beforeWorkspaceId) is { } anchorId)
            {
                var anchor = await query.Where(member => member.WorkspaceId == anchorId)
                    .Select(member => new { member.WorkspaceId, member.Workspace!.Name }).SingleOrDefaultAsync(cancellationToken)
                    ?? throw MissingDiscoveryAnchor();
                position = new(anchor.WorkspaceId, anchor.Name);
            }

            var backward = beforeWorkspaceId.HasValue;

            var items = await OrderDiscoveryWorkspaces(query, position, backward, inclusive, collation)
                .Take(read.PageSize + 1)
                .Select(member => new WorkspaceDto
                {
                    Id = member.WorkspaceId,
                    Name = member.Workspace!.Name,
                    Description = member.Workspace.Description,
                    Slug = member.Workspace.Slug,
                    Role = member.Role,
                    CreatedAt = member.Workspace.CreatedAt,
                    ArchivedAt = member.Workspace.ArchivedAt,
                    BoardCount = db.Boards.Count(board => board.WorkspaceId == member.WorkspaceId),
                    ListCount = db.Lists.Count(list => list.WorkspaceId == member.WorkspaceId && list.ArchivedAt == null)
                })
                .ToListAsync(cancellationToken);

            var sliced = Slice(items, read.PageSize, item => new(item.Id, item.Name), count, totals);

            return backward ? ReverseDiscoverySlice(sliced) : sliced;
        }, cancellationToken);

    public Task<CollectionPageResult<BoardSummaryDto>> ReadBoardsAsync(
        CollectionPageRead read,
        bool includeArchived,
        CancellationToken cancellationToken,
        DiscoveryPageFilters? filters = null,
        int? anchorBoardId = null,
        bool includeMetadata = false,
        int? beforeBoardId = null) =>
        ReadAsync(read, async db =>
        {
            var query = db.Boards.AsNoTracking().Where(board => board.WorkspaceId == read.WorkspaceId);

            var activeStates = query.Select(board => board.ArchivedAt == null);
            var archive = filters?.Archive ?? (includeArchived ? "all" : "active");

            if (archive == "active")
            {
                query = query.Where(board => board.ArchivedAt == null);
            }

            if (archive == "archived")
            {
                query = query.Where(board => board.ArchivedAt != null);
            }

            var collation = PagingTextCollation(db);

            if (!string.IsNullOrEmpty(filters?.Query))
            {
                query = query.Where(board =>
                    EF.Functions.Collate(PagingTextFunctions.Fold(board.Name), collation).Contains(PagingTextFunctions.Fold(filters.Query)) ||
                    EF.Functions.Collate(PagingTextFunctions.Fold(board.Notes), collation).Contains(PagingTextFunctions.Fold(filters.Query)));
            }

            var (count, totals) = await ReadDiscoveryCountsAsync(read, activeStates, query, archive, filters?.Query, cancellationToken);
            if (count == 0 && anchorBoardId is null && beforeBoardId is null)
            {
                return EmptyFirstPage<BoardSummaryDto>(totals);
            }

            var position = read.After;
            var inclusive = position is null && anchorBoardId.HasValue;

            if (position is null && (anchorBoardId ?? beforeBoardId) is { } anchorId)
            {
                var anchor = await query.Where(board => board.Id == anchorId)
                    .Select(board => new { board.Id, board.Name }).SingleOrDefaultAsync(cancellationToken)
                    ?? throw MissingDiscoveryAnchor();
                position = new(anchor.Id, anchor.Name);
            }

            var backward = beforeBoardId.HasValue;

            var items = await OrderDiscoveryBoards(query, position, backward, inclusive, collation)
                .Take(read.PageSize + 1)
                .Select(board => new BoardSummaryDto(
                    board.Id,
                    board.WorkspaceId,
                    board.Name,
                    board.Notes.Length > 256 ? board.Notes.Substring(0, 256) : board.Notes,
                    board.CreatedAt,
                    board.ArchivedAt,
                    board.Tasks.Count(task => !task.IsArchived),
                    includeMetadata
                        ? new BoardMetadataDto(board.Id, board.WorkspaceId, board.Name, board.Notes, board.CreatedAt, board.ArchivedAt)
                        : null)
                {
                    ColumnCount = db.Columns.Count(column => column.BoardId == board.Id)
                })
                .ToListAsync(cancellationToken);

            var sliced = Slice(items, read.PageSize, item => new(item.Id, item.Name), count, totals);

            return backward ? ReverseDiscoverySlice(sliced) : sliced;
        }, cancellationToken);

    public Task<CollectionPageResult<TaskListSummaryDto>> ReadListsAsync(
        CollectionPageRead read,
        bool includeArchived,
        CancellationToken cancellationToken,
        DiscoveryPageFilters? filters = null,
        int? anchorListId = null,
        bool includeMetadata = false,
        int? beforeListId = null) =>
        ReadAsync(read, async db =>
        {
            var query = db.Lists.AsNoTracking().Where(list => list.WorkspaceId == read.WorkspaceId);

            var activeStates = query.Select(list => list.ArchivedAt == null);
            var archive = filters?.Archive ?? (includeArchived ? "all" : "active");

            if (archive == "active")
            {
                query = query.Where(list => list.ArchivedAt == null);
            }

            if (archive == "archived")
            {
                query = query.Where(list => list.ArchivedAt != null);
            }

            var collation = PagingTextCollation(db);

            if (!string.IsNullOrEmpty(filters?.Query))
            {
                query = query.Where(list =>
                    EF.Functions.Collate(PagingTextFunctions.Fold(list.Name), collation).Contains(PagingTextFunctions.Fold(filters.Query)) ||
                    EF.Functions.Collate(PagingTextFunctions.Fold(list.Notes), collation).Contains(PagingTextFunctions.Fold(filters.Query)));
            }

            var (count, totals) = await ReadDiscoveryCountsAsync(read, activeStates, query, archive, filters?.Query, cancellationToken);
            if (count == 0 && anchorListId is null && beforeListId is null)
            {
                return EmptyFirstPage<TaskListSummaryDto>(totals);
            }

            var position = read.After;
            var inclusive = position is null && anchorListId.HasValue;

            if (position is null && (anchorListId ?? beforeListId) is { } anchorId)
            {
                var anchor = await query.Where(list => list.Id == anchorId)
                    .Select(list => new { list.Id, list.SortOrder }).SingleOrDefaultAsync(cancellationToken)
                    ?? throw MissingDiscoveryAnchor();
                position = new(anchor.Id, Order: anchor.SortOrder);
            }

            var backward = beforeListId.HasValue;

            var items = await OrderDiscoveryLists(query, position, backward, inclusive)
                .Take(read.PageSize + 1)
                .Select(list => new TaskListSummaryDto(
                    list.Id,
                    list.WorkspaceId,
                    list.Name,
                    list.Notes.Length > 256 ? list.Notes.Substring(0, 256) : list.Notes,
                    list.ColorHex,
                    list.IconKey,
                    list.SortOrder,
                    list.CreatedAt,
                    list.UpdatedAt,
                    list.ArchivedAt,
                    list.Items.Count(item => item.ArchivedAt == null),
                    list.Items.Count(item => item.ArchivedAt == null && item.IsCompleted),
                    includeMetadata
                        ? new TaskListMetadataDto(list.Id, list.WorkspaceId, list.Name, list.Notes,
                            list.ColorHex, list.IconKey, list.SortOrder, list.CreatedAt, list.UpdatedAt, list.ArchivedAt)
                        : null))
                .ToListAsync(cancellationToken);

            var sliced = Slice(items, read.PageSize, item => new(item.Id, Order: item.SortOrder), count, totals);

            return backward ? ReverseDiscoverySlice(sliced) : sliced;
        }, cancellationToken);

    private static async Task<(long? Count, PageCountsDto? Totals)> ReadDiscoveryCountsAsync<T>(
        CollectionPageRead read, IQueryable<bool> activeStates, IQueryable<T> matches, string archive,
        string? search, CancellationToken cancellationToken)
    {
        if (read.After is not null) return (null, null);

        // Archive counters describe the entire authorized catalog. Only the matching
        // count uses the search predicate, and none of the counts use the page anchor.
        var searching = !string.IsNullOrEmpty(search);
        var row = await activeStates.GroupBy(_ => 1).Select(group => new
        {
            Active = group.LongCount(active => active),
            Archived = group.LongCount(active => !active),
            Matches = searching ? matches.LongCount() : 0L
        }).SingleOrDefaultAsync(cancellationToken);
        if (row is null) return (0, new PageCountsDto(0, 0));
        var count = searching ? row.Matches : archive switch
        {
            "active" => row.Active,
            "archived" => row.Archived,
            _ => checked(row.Active + row.Archived)
        };
        return (count, new PageCountsDto(row.Active, row.Archived));
    }

    private static CollectionPageException MissingDiscoveryAnchor() =>
        new("paging_resource_not_found", "The requested collection item was not found.");

    public Task<CollectionPageResult<TaskSummaryDto>> ReadTasksAsync(
        CollectionPageRead read,
        TaskSearchOptions options,
        CancellationToken cancellationToken,
        bool includeMetadata = false) =>
        ReadAsync(read, async db =>
        {
            var query = FilterTasks(db, read.WorkspaceId, options);

            if (options.EffectiveColumnId is { } columnId)
            {
                query = await FilterEffectiveColumnAsync(db, query, read.WorkspaceId, options.BoardId!.Value, columnId, cancellationToken);
            }

            if (options.ColumnGroup is not null)
            {
                var defaultName = await ReadDefaultColumnNameAsync(db, options.BoardId!.Value, cancellationToken);
                var collation = PagingTextCollation(db);
                query = query.Where(task => EF.Functions.Collate(PagingTextFunctions.Fold(
                    string.IsNullOrWhiteSpace(task.Category) ? defaultName : task.Category), collation) == options.ColumnGroup);
            }

            var count = read.After is null ? await query.LongCountAsync(cancellationToken) : (long?)null;
            var timeZone = TaskDatabaseTimeZone(db, options.TimeZoneId);

            var after = read.After;
            var includeAnchorId = 0;

            if (after is null && options.AnchorTaskId is { } anchorId)
            {
                after = await ReadTaskAnchorAsync(query, options.Sort, timeZone, anchorId, cancellationToken);
                includeAnchorId = anchorId;
            }

            var backward = options.BeforeTaskId.HasValue;

            if (after is null && options.BeforeTaskId is { } beforeId)
            {
                after = await ReadTaskAnchorAsync(query, options.Sort, timeZone, beforeId, cancellationToken);
            }

            var ordered = backward
                ? OrderTasksBefore(db, query, options.Sort, timeZone, after!, options.EffectiveColumnId.HasValue)
                : OrderTasks(db, query, options.Sort, timeZone, after, includeAnchorId, options.EffectiveColumnId.HasValue);

            var rows = await ReadTaskPageRowsAsync(db, ordered, read.PageSize, options.Sort,
                timeZone, includeMetadata, cancellationToken);

            var sliced = Slice(rows, read.PageSize, row => TaskPosition(row.Task, options.Sort, row.DueSortTicks), count);

            var visible = sliced.Items.Select(row => row.Task);
            // Reverse seek chooses the closest predecessors in SQL, then restores display order.
            // The issued continuation still points to the earliest retained row in seek order.
            if (backward)
            {
                visible = visible.Reverse();
            }

            return ((IReadOnlyList<TaskSummaryDto>)visible.ToArray(), sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts);
        }, cancellationToken);

    private static IQueryable<TaskEntity> FilterTasks(
        KanbanDbContext db,
        int workspaceId,
        TaskSearchOptions options)
    {
        var query = db.Tasks.AsNoTracking().Where(task => task.Board != null && task.Board.WorkspaceId == workspaceId);

        var archive = options.Archive ?? (options.IncludeArchived ? "all" : "active");

        if (archive == "active")
        {
            query = query.Where(task => !task.IsArchived);
        }

        if (archive == "archived")
        {
            query = query.Where(task => task.IsArchived);
        }

        if (options.BoardId is { } boardId)
        {
            query = query.Where(task => task.BoardId == boardId);
        }

        if (!string.IsNullOrEmpty(options.Column))
        {
            query = query.Where(task => task.Category == options.Column);
        }

        if (!string.IsNullOrEmpty(options.Priority))
        {
            query = query.Where(task => task.ColorKey == options.Priority);
        }

        if (!string.IsNullOrEmpty(options.Query))
        {
            var needle = options.Query;
            var collation = PagingTextCollation(db);
            query = query.Where(task =>
                EF.Functions.Collate(PagingTextFunctions.Fold(task.Title), collation).Contains(PagingTextFunctions.Fold(needle)) ||
                EF.Functions.Collate(PagingTextFunctions.Fold(task.Description), collation).Contains(PagingTextFunctions.Fold(needle)) ||
                EF.Functions.Collate(PagingTextFunctions.Fold(task.Tags), collation).Contains(PagingTextFunctions.Fold(needle)) ||
                EF.Functions.Collate(PagingTextFunctions.Fold(task.Category), collation).Contains(PagingTextFunctions.Fold(needle)) ||
                EF.Functions.Collate(PagingTextFunctions.Fold(task.Board!.Name), collation).Contains(PagingTextFunctions.Fold(needle)) ||
                task.Attachments.Any(attachment => EF.Functions.Collate(PagingTextFunctions.Fold(attachment.FileName), collation).Contains(PagingTextFunctions.Fold(needle))) ||
                task.Steps.Any(step => EF.Functions.Collate(PagingTextFunctions.Fold(step.Title), collation).Contains(PagingTextFunctions.Fold(needle))) ||
                task.NoteVersions.Any(note => EF.Functions.Collate(PagingTextFunctions.Fold(note.Content), collation).Contains(PagingTextFunctions.Fold(needle))));
        }

        if (db.Database.IsSqlite())
        {
            if (options.From.HasValue)
            {
                query = query.Where(task => task.DueAt == null || SqliteDateFunctions.UtcTicks(task.DueAt) >= SqliteDateFunctions.UtcTicks(options.From));
            }

            if (options.To.HasValue)
            {
                query = query.Where(task => task.DueAt == null || SqliteDateFunctions.UtcTicks(task.DueAt) <= SqliteDateFunctions.UtcTicks(options.To));
            }
        }
        else
        {
            if (options.From.HasValue)
            {
                query = query.Where(task => task.DueAt == null || task.DueAt >= options.From);
            }

            if (options.To.HasValue)
            {
                query = query.Where(task => task.DueAt == null || task.DueAt <= options.To);
            }
        }

        return query;
    }

    private async Task<CollectionPageResult<T>> ReadAsync<T>(
        CollectionPageRead read,
        Func<KanbanDbContext, Task<(IReadOnlyList<T> Items, PagePosition? Next, long? Count, PageCountsDto? Counts, ListItemPageCountsDto? ItemCounts)>> query,
        CancellationToken cancellationToken,
        bool includeWorkspaceRevisions = false)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(TimeSpan.FromSeconds(10));
        var version = await ReadAuthorizedVersionAsync(db, read, includeWorkspaceRevisions, cancellationToken);

        if (read.ExpectedVersion is not null && read.ExpectedVersion != version)
        {
            throw Changed();
        }

        var result = await query(db);
        var tagDisplay = await TagDisplayProjection.ReadPageAsync(db, read.WorkspaceId, result.Items, cancellationToken);
        var currentVersion = await ReadAuthorizedVersionAsync(db, read, includeWorkspaceRevisions, cancellationToken);

        if (currentVersion != version)
        {
            throw Changed();
        }

        return new(result.Items, result.Next, version, result.Count, result.Counts, result.ItemCounts)
        {
            TagDisplay = tagDisplay
        };
    }

    private static async Task<string> ReadAuthorizedVersionAsync(
        KanbanDbContext db,
        CollectionPageRead read,
        bool includeWorkspaceRevisions,
        CancellationToken cancellationToken)
    {
        if (includeWorkspaceRevisions)
        {
            // The revision snapshot checks profile existence and active membership
            // atomically. Read it both before and after the bounded query.
            return await WorkspaceCollectionRevisionReader.ReadAsync(db, read.AccountId,
                read.WorkspaceId == 0 ? null : read.WorkspaceId, cancellationToken);
        }

        var authorized = AuthorizedCollectionScopes(db, read.AccountId, read.WorkspaceId);
        var scope = RevisionScope(read.AccountId, read.WorkspaceId);
        var snapshot = await authorized.Select(id => new
        {
            ScopeId = id,
            Revision = db.CollectionRevisions.Where(item => item.Scope == scope)
                .Select(item => (long?)item.Revision).SingleOrDefault()
        }).SingleOrDefaultAsync(cancellationToken) ?? throw MissingCollection();
        return snapshot.Revision?.ToString(CultureInfo.InvariantCulture)
            ?? throw RevisionUnavailable();
    }

    private static IQueryable<int> AuthorizedCollectionScopes(KanbanDbContext db, int accountId, int workspaceId) =>
        workspaceId == 0
            ? db.UserProfiles.Where(profile => profile.Id == accountId).Select(profile => 0)
            : db.WorkspaceMembers.Where(member => member.UserProfileId == accountId && member.WorkspaceId == workspaceId &&
                member.Workspace != null && member.Workspace.DeletionToken == null && member.Workspace.ArchivedAt == null)
                .Select(member => member.WorkspaceId);

    private static string RevisionScope(int accountId, int workspaceId) =>
        workspaceId == 0 ? $"account:{accountId}" : $"workspace:{workspaceId}";

    private static CollectionPageException RevisionUnavailable() =>
        new("paging_revision_unavailable", "Collection paging is temporarily unavailable.");

    private static CollectionPageException MissingCollection() =>
        new("paging_resource_not_found", "The requested collection was not found.");

    private static (IReadOnlyList<T> Items, PagePosition? Next, long? Count, PageCountsDto? Counts, ListItemPageCountsDto? ItemCounts)
        EmptyFirstPage<T>(PageCountsDto? totals = null) => ([], null, 0, totals, null);

    private static (IReadOnlyList<T> Items, PagePosition? Next, long? Count, PageCountsDto? Counts, ListItemPageCountsDto? ItemCounts) Slice<T>(
        List<T> items,
        int pageSize,
        Func<T, PagePosition> position,
        long? count,
        PageCountsDto? counts = null,
        ListItemPageCountsDto? itemCounts = null)
    {
        PagePosition? next = null;

        if (items.Count > pageSize)
        {
            items.RemoveAt(items.Count - 1);
            next = position(items[^1]);
        }

        return (items, next, count, counts, itemCounts);
    }

    private static CollectionPageException Changed() =>
        new("paging_collection_changed", "This collection changed. Refresh it before loading another page.");
}
