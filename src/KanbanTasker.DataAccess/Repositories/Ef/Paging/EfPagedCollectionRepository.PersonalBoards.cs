using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public Task<CollectionPageResult<AgendaBoardSummaryDto>> ReadPersonalBoardsAsync(
        CollectionPageRead read,
        AgendaBoardsQuery query,
        CancellationToken token) => ReadAsync(read, async db =>
        {
            var workspaces = HomeWorkspaces(db, read);
            var collation = PagingTextCollation(db);
            var source = db.Boards.AsNoTracking().Where(board => board.WorkspaceId.HasValue &&
                workspaces.Contains(board.WorkspaceId.Value) && board.ArchivedAt == null).Select(board => new PersonalBoardRow
                {
                    Board = board,
                    Label = EF.Functions.Collate((query.BoardLabelStyle == AgendaBoardLabelStyle.WorkspaceQualified
                        ? board.Workspace!.Name + " - " + board.Name : board.Name) + "#", collation)
                });

            if (query.Query.Length > 0)
            {
                source = source.Where(row =>
                    EF.Functions.Collate(PagingTextFunctions.Fold(row.Label.Substring(0, row.Label.Length - 1)), collation)
                        .Contains(PagingTextFunctions.Fold(query.Query)));
            }

            var count = read.After is null ? await source.LongCountAsync(token) : (long?)null;

            var position = read.After;
            var inclusiveId = 0;

            if (position is null && (query.AnchorBoardId ?? query.BeforeBoardId) is { } id)
            {
                var anchor = await source.Where(row => row.Board.Id == id).Select(row => new { row.Board.Id, row.Label, Length = row.Label.Length })
                    .SingleOrDefaultAsync(token) ?? throw MissingDiscoveryAnchor();
                position = new(anchor.Id, anchor.Label, ParentId: anchor.Length);
                inclusiveId = query.AnchorBoardId.HasValue ? id : 0;
            }

            var backward = query.BeforeBoardId.HasValue;

            var rows = position is null ? source : SeekPersonalBoards(source, position, inclusiveId, backward);

            var ordered = backward
                ? rows.OrderByDescending(row => row.Label.Substring(0, row.Label.Length - 1)).ThenByDescending(row => row.Label.Length).ThenByDescending(row => row.Board.Id)
                : rows.OrderBy(row => row.Label.Substring(0, row.Label.Length - 1)).ThenBy(row => row.Label.Length).ThenBy(row => row.Board.Id);

            var items = await ordered.Take(read.PageSize + 1)
                .Select(row => new PersonalBoardPosition(row.Board.Id, row.Label, row.Label.Length)).ToListAsync(token);

            if (items.Count == 0)
            {
                return ((IReadOnlyList<AgendaBoardSummaryDto>)[], (PagePosition?)null, count, (PageCountsDto?)null, (ListItemPageCountsDto?)null);
            }

            var ids = items.Select(row => row.Id).ToArray();
            var details = await source.Where(row => ids.Contains(row.Board.Id)).Select(row => new AgendaBoardSummaryDto(
                row.Board.Id, row.Board.WorkspaceId!.Value, row.Board.Workspace!.Name, row.Board.Name,
                row.Board.Notes.Length > 256 ? row.Board.Notes.Substring(0, 256) : row.Board.Notes,
                row.Board.CreatedAt, row.Board.ArchivedAt, row.Board.Tasks.Count(task => !task.IsArchived))
            {
                DisplayLabel = row.Label.Substring(0, row.Label.Length - 1)
            }).ToDictionaryAsync(board => board.Id, token);

            if (details.Count != items.Count)
            {
                throw Changed();
            }

            var sliced = Slice(items, read.PageSize, board => new(board.Id, board.Label, ParentId: board.Length), count);
            var display = backward ? sliced.Items.Reverse() : sliced.Items;

            return ((IReadOnlyList<AgendaBoardSummaryDto>)display.Select(row => details[row.Id]).ToArray(),
                sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts);
        }, token, includeWorkspaceRevisions: true);

    private static IQueryable<PersonalBoardRow> SeekPersonalBoards(
        IQueryable<PersonalBoardRow> rows,
        PagePosition p,
        int inclusiveId,
        bool backward)
    {
        var title = p.Text[..^1];

        return backward
            ? rows.Where(row => string.Compare(row.Label.Substring(0, row.Label.Length - 1), title) < 0 ||
                row.Label.Substring(0, row.Label.Length - 1) == title && row.Label.Length < p.ParentId ||
                row.Label.Substring(0, row.Label.Length - 1) == title && row.Label.Length == p.ParentId && row.Board.Id < p.Id)
            : rows.Where(row => row.Board.Id == inclusiveId || string.Compare(row.Label.Substring(0, row.Label.Length - 1), title) > 0 ||
                row.Label.Substring(0, row.Label.Length - 1) == title && row.Label.Length > p.ParentId ||
                row.Label.Substring(0, row.Label.Length - 1) == title && row.Label.Length == p.ParentId && row.Board.Id > p.Id);
    }

    private sealed class PersonalBoardRow
    {
        public required BoardEntity Board
        {
            get; init;
        }
        public required string Label
        {
            get; init;
        }
    }
    private sealed record PersonalBoardPosition(int Id, string Label, int Length);
}
