using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public Task<CollectionPageResult<BoardColumnSummaryDto>> ReadBoardColumnsAsync(
        CollectionPageRead read,
        int boardId,
        TaskSearchOptions filters,
        CancellationToken cancellationToken,
        BoardColumnPageAnchor? anchor = null) =>
        ReadAsync(read, async db =>
        {
            if (!await db.Boards.AnyAsync(board => board.Id == boardId && board.WorkspaceId == read.WorkspaceId, cancellationToken))
            {
                throw new CollectionPageException("paging_resource_not_found", "The board was not found.");
            }

            var defaultName = await ReadDefaultColumnNameAsync(db, boardId, cancellationToken);
            var collation = PagingTextCollation(db);
            var tasks = FilterTasks(db, read.WorkspaceId, filters);
            var columns = db.Columns.AsNoTracking().Where(column => column.BoardId == boardId);
            var groups = tasks.GroupBy(task => EF.Functions.Collate(
                    PagingTextFunctions.Fold(string.IsNullOrWhiteSpace(task.Category) ? defaultName : task.Category), collation))
                .Select(group => new { Key = group.Key, Count = group.LongCount(), FirstId = group.Min(task => task.Id) });
            var configured = columns.Select(column => new BoardColumnRow
            {
                Id = column.Id,
                Section = 0,
                Position = column.Position,
                FirstTaskId = 0,
                Name = string.IsNullOrWhiteSpace(column.ColumnName) ? defaultName : column.ColumnName,
                GroupKey = EF.Functions.Collate(PagingTextFunctions.Fold(
                    string.IsNullOrWhiteSpace(column.ColumnName) ? defaultName : column.ColumnName), collation),
                MaxTaskLimit = column.MaxTaskLimit,
                Width = column.Width,
                ColorHex = column.ColorHex,
                IsArchive = column.IsArchive,
                IsCompleted = column.IsCompleted,
                IsFuture = column.IsFuture,
                TaskCount = tasks.LongCount(task => EF.Functions.Collate(PagingTextFunctions.Fold(
                    string.IsNullOrWhiteSpace(task.Category) ? defaultName : task.Category), collation) ==
                    EF.Functions.Collate(PagingTextFunctions.Fold(string.IsNullOrWhiteSpace(column.ColumnName) ? defaultName : column.ColumnName), collation))
            });
            var orphaned = groups.Where(group => !columns.Any(column =>
                    EF.Functions.Collate(PagingTextFunctions.Fold(string.IsNullOrWhiteSpace(column.ColumnName) ? defaultName : column.ColumnName), collation) == group.Key))
                .Select(group => new BoardColumnRow
                {
                    Id = 0,
                    Section = 1,
                    Position = int.MaxValue,
                    FirstTaskId = group.FirstId,
                    Name = string.Empty,
                    GroupKey = group.Key,
                    MaxTaskLimit = 0,
                    Width = 260,
                    ColorHex = string.Empty,
                    IsArchive = false,
                    IsCompleted = false,
                    IsFuture = false,
                    TaskCount = group.Count
                });

            var rows = configured.Concat(orphaned);

            var count = read.After is null ? await rows.LongCountAsync(cancellationToken) : (long?)null;

            var position = read.After;
            var includeAnchor = false;

            if (position is null && anchor is not null)
            {
                var candidates = anchor.AnchorColumnId is { } columnId
                    ? rows.Where(row => row.Section == 0 && row.Id == columnId)
                    : rows.Where(row => row.Section == 1 && row.GroupKey == anchor.AnchorGroupKey);
                var anchored = await candidates.SingleOrDefaultAsync(cancellationToken)
                    ?? throw new CollectionPageException("paging_resource_not_found", "The requested column anchor was not found.");
                position = new(anchored.Id, anchored.GroupKey, anchored.Position, anchored.Section);
                includeAnchor = true;
            }

            if (position is { } after)
            {
                rows = rows.Where(row => row.Section > after.ParentId ||
                                (row.Section == after.ParentId && row.Position > after.Order) ||
                                (row.Section == after.ParentId && row.Position == after.Order && string.Compare(row.GroupKey, after.Text) > 0) ||
                                (row.Section == after.ParentId && row.Position == after.Order && row.GroupKey == after.Text &&
                                    (row.Id > after.Id || includeAnchor && row.Id == after.Id)));
            }

            var page = await rows.OrderBy(row => row.Section).ThenBy(row => row.Position).ThenBy(row => row.GroupKey).ThenBy(row => row.Id)
                            .Take(read.PageSize + 1).ToListAsync(cancellationToken);
            var orphanIds = page.Where(row => row.Section == 1).Select(row => row.FirstTaskId).ToArray();
            var names = orphanIds.Length == 0 ? new Dictionary<int, string>()
                : await tasks.Where(task => orphanIds.Contains(task.Id)).Select(task => new { task.Id, task.Category })
                    .ToDictionaryAsync(task => task.Id, task => task.Category, cancellationToken);

            var sliced = Slice(page, read.PageSize, row => new(row.Id, row.GroupKey, row.Position, row.Section), count);

            return ((IReadOnlyList<BoardColumnSummaryDto>)sliced.Items.Select(row => new BoardColumnSummaryDto(
                row.Id, boardId, row.Section == 0 ? row.Name :
                    names.TryGetValue(row.FirstTaskId, out var name) && !string.IsNullOrWhiteSpace(name) ? name : defaultName,
                row.GroupKey, row.Position, row.MaxTaskLimit, row.Width, row.ColorHex,
                row.IsArchive, row.IsCompleted, row.IsFuture, row.TaskCount)
            {
                DefaultCategory = defaultName
            }).ToArray(),
                sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts);
        }, cancellationToken);

    private static async Task<string> ReadDefaultColumnNameAsync(
        KanbanDbContext db,
        int boardId,
        CancellationToken cancellationToken) =>
        await db.Columns.Where(column => column.BoardId == boardId && !string.IsNullOrWhiteSpace(column.ColumnName))
            .OrderBy(column => column.Position).ThenBy(column => column.Id).Select(column => column.ColumnName)
            .FirstOrDefaultAsync(cancellationToken) ?? "Open";

    private sealed class BoardColumnRow
    {
        public int Id
        {
            get; init;
        }
        public int Section
        {
            get; init;
        }
        public int Position
        {
            get; init;
        }
        public int FirstTaskId
        {
            get; init;
        }
        public string Name { get; init; } = string.Empty;
        public string GroupKey { get; init; } = string.Empty;
        public int MaxTaskLimit
        {
            get; init;
        }
        public double Width
        {
            get; init;
        }
        public string ColorHex { get; init; } = string.Empty;
        public bool IsArchive
        {
            get; init;
        }
        public bool IsCompleted
        {
            get; init;
        }
        public bool IsFuture
        {
            get; init;
        }
        public long TaskCount
        {
            get; init;
        }
    }
}
