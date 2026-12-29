using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public Task<CollectionPageResult<ConfiguredColumnDto>> ReadConfiguredColumnsAsync(
        CollectionPageRead read,
        int boardId,
        string query,
        CancellationToken cancellationToken,
        int? anchorColumnId = null,
        int? beforeColumnId = null) =>
        ReadAsync(read, async db =>
        {
            await RequireConfiguredBoardAsync(db, read.WorkspaceId, boardId, cancellationToken);
            var collation = PagingTextCollation(db);
            var columns = db.Columns.AsNoTracking().Where(column => column.BoardId == boardId);

            if (query.Length > 0)
            {
                columns = columns.Where(column => EF.Functions.Collate(PagingTextFunctions.Fold(column.ColumnName),
                                collation).Contains(PagingTextFunctions.Fold(query)));
            }

            var count = read.After is null ? await columns.LongCountAsync(cancellationToken) : (long?)null;

            var position = read.After;

            if (position is null && (anchorColumnId ?? beforeColumnId) is int anchorId)
            {
                var anchor = await columns.Where(column => column.Id == anchorId)
                    .Select(column => new { column.Position, column.Id }).SingleOrDefaultAsync(cancellationToken)
                    ?? throw new CollectionPageException("paging_resource_not_found", "The configured column anchor was not found.");
                position = new(anchor.Id, Order: anchor.Position);
            }

            var backward = beforeColumnId.HasValue;

            var rows = await OrderConfiguredColumns(columns, position, backward,
                    read.After is null ? anchorColumnId : null)
                .Take(read.PageSize + 1).Select(column => new ConfiguredColumnDto(
                    column.Id, column.BoardId, column.ColumnName, column.Position, new ColumnDto
                    {
                        Id = column.Id,
                        BoardId = column.BoardId,
                        ColumnName = column.ColumnName,
                        Position = column.Position,
                        MaxTaskLimit = column.MaxTaskLimit,
                        Width = column.Width,
                        ColorHex = column.ColorHex,
                        IsArchive = column.IsArchive,
                        IsCompleted = column.IsCompleted,
                        IsFuture = column.IsFuture
                    })).ToListAsync(cancellationToken);

            var sliced = Slice(rows, read.PageSize, column => new(column.Id, Order: column.Position), count);

            return backward
                ? ((IReadOnlyList<ConfiguredColumnDto>)sliced.Items.Reverse().ToArray(), sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts)
                : sliced;
        }, cancellationToken);

    public Task<CollectionPageResult<ConfiguredColumnSelectionDto>> ReadConfiguredColumnSelectionAsync(
        CollectionPageRead read,
        int boardId,
        string? name,
        CancellationToken cancellationToken,
        int? columnId = null) =>
        ReadAsync(read, async db =>
        {
            await RequireConfiguredBoardAsync(db, read.WorkspaceId, boardId, cancellationToken);
            var defaultName = await ReadDefaultColumnNameAsync(db, boardId, cancellationToken);
            var collation = PagingTextCollation(db);
            var lookup = name ?? defaultName;
            var first = await db.Columns.AsNoTracking().Where(column => column.BoardId == boardId)
                .OrderBy(column => column.Position).ThenBy(column => column.Id)
                .Select(column => new ConfiguredColumnDto(column.Id, column.BoardId, column.ColumnName, column.Position, new ColumnDto
                {
                    Id = column.Id,
                    BoardId = column.BoardId,
                    ColumnName = column.ColumnName,
                    Position = column.Position,
                    MaxTaskLimit = column.MaxTaskLimit,
                    Width = column.Width,
                    ColorHex = column.ColorHex,
                    IsArchive = column.IsArchive,
                    IsCompleted = column.IsCompleted,
                    IsFuture = column.IsFuture
                })).FirstOrDefaultAsync(cancellationToken);
            var candidates = db.Columns.AsNoTracking().Where(column => column.BoardId == boardId);
            candidates = columnId is { } exactId ? candidates.Where(column => column.Id == exactId)
                : candidates.Where(column => EF.Functions.Collate(PagingTextFunctions.Fold(column.ColumnName), collation)
                    == PagingTextFunctions.Fold(lookup));
            var selected = await candidates
                .OrderBy(column => column.Position).ThenBy(column => column.Id)
                .Select(column => new ConfiguredColumnDto(column.Id, column.BoardId, column.ColumnName, column.Position, new ColumnDto
                {
                    Id = column.Id,
                    BoardId = column.BoardId,
                    ColumnName = column.ColumnName,
                    Position = column.Position,
                    MaxTaskLimit = column.MaxTaskLimit,
                    Width = column.Width,
                    ColorHex = column.ColorHex,
                    IsArchive = column.IsArchive,
                    IsCompleted = column.IsCompleted,
                    IsFuture = column.IsFuture
                }))
                .FirstOrDefaultAsync(cancellationToken);

            if (columnId is not null && selected is null)
            {
                throw new CollectionPageException("paging_resource_not_found", "The configured column was not found.");
            }

            return Slice(new List<ConfiguredColumnSelectionDto> { new(selected, defaultName, FirstConfiguredColumn: first) }, 1,
                            _ => new(0), 1);
        }, cancellationToken);

    private static async Task RequireConfiguredBoardAsync(
        KanbanDbContext db,
        int workspaceId,
        int boardId,
        CancellationToken cancellationToken)
    {
        if (!await db.Boards.AnyAsync(board => board.Id == boardId && board.WorkspaceId == workspaceId, cancellationToken))
        {
            throw new CollectionPageException("paging_resource_not_found", "The board was not found.");
        }
    }
}
