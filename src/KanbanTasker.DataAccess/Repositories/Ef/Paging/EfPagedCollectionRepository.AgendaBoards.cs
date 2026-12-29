using System.Text.Json;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public Task<CollectionPageResult<AgendaBoardSummaryDto>> ReadAgendaBoardsAsync(
        CollectionPageRead read,
        AgendaBoardsQuery filters,
        CancellationToken cancellationToken) =>
        ReadAsync(read, async db =>
        {
            var workspaces = db.WorkspaceMembers.Where(member => member.UserProfileId == read.AccountId
                && member.Workspace != null && member.Workspace.ArchivedAt == null && member.Workspace.DeletionToken == null)
                .Select(member => member.WorkspaceId);

            if (read.WorkspaceId != 0)
            {
                workspaces = workspaces.Where(id => id == read.WorkspaceId);
            }

            var boards = db.Boards.AsNoTracking().Where(board => board.WorkspaceId.HasValue
                            && workspaces.Contains(board.WorkspaceId.Value) && board.ArchivedAt == null);
            var collation = PagingTextCollation(db);
            var query = filters.Query;

            if (query.Length > 0)
            {
                boards = boards.Where(board =>
                                EF.Functions.Collate(PagingTextFunctions.Fold(board.Name), collation).Contains(PagingTextFunctions.Fold(query)) ||
                                EF.Functions.Collate(PagingTextFunctions.Fold(board.Workspace!.Name), collation).Contains(PagingTextFunctions.Fold(query)));
            }

            var count = read.After is null ? await boards.LongCountAsync(cancellationToken) : (long?)null;

            var position = read.After;
            var inclusiveId = 0;

            if (position is null && (filters.AnchorBoardId ?? filters.BeforeBoardId) is { } anchorId)
            {
                var anchor = await boards.Where(board => board.Id == anchorId)
                    .Select(board => new { board.Id, WorkspaceName = board.Workspace!.Name, board.Name })
                    .SingleOrDefaultAsync(cancellationToken) ?? throw MissingDiscoveryAnchor();
                position = new(anchor.Id, JsonSerializer.Serialize(new[] { anchor.WorkspaceName, anchor.Name }));
                inclusiveId = filters.AnchorBoardId.HasValue ? anchorId : 0;
            }

            var backward = filters.BeforeBoardId.HasValue;

            if (position is { } after)
            {
                var names = JsonSerializer.Deserialize<string[]>(after.Text);

                if (names is not { Length: 2 })
                {
                    throw new CollectionPageException("paging_cursor_invalid", "The agenda board cursor is invalid.");
                }

                var workspaceName = names[0];
                var boardName = names[1];
                boards = backward ? BeforeStandardAgendaBoards(boards, after.Id, workspaceName, boardName, collation) : boards.Where(board =>
                    board.Id == inclusiveId ||
                    string.Compare(EF.Functions.Collate(PagingTextFunctions.Fold(board.Workspace!.Name), collation), PagingTextFunctions.Fold(workspaceName)) > 0 ||
                    (EF.Functions.Collate(PagingTextFunctions.Fold(board.Workspace.Name), collation) == PagingTextFunctions.Fold(workspaceName)
                        && string.Compare(EF.Functions.Collate(PagingTextFunctions.Fold(board.Name), collation), PagingTextFunctions.Fold(boardName)) > 0) ||
                    (EF.Functions.Collate(PagingTextFunctions.Fold(board.Workspace.Name), collation) == PagingTextFunctions.Fold(workspaceName)
                        && EF.Functions.Collate(PagingTextFunctions.Fold(board.Name), collation) == PagingTextFunctions.Fold(boardName) && board.Id > after.Id));
            }

            var ordered = backward
                ? boards.OrderByDescending(board => EF.Functions.Collate(PagingTextFunctions.Fold(board.Workspace!.Name), collation))
                    .ThenByDescending(board => EF.Functions.Collate(PagingTextFunctions.Fold(board.Name), collation)).ThenByDescending(board => board.Id)
                : boards.OrderBy(board => EF.Functions.Collate(PagingTextFunctions.Fold(board.Workspace!.Name), collation))
                    .ThenBy(board => EF.Functions.Collate(PagingTextFunctions.Fold(board.Name), collation)).ThenBy(board => board.Id);

            var items = await ordered.Take(read.PageSize + 1).Select(board => new AgendaBoardSummaryDto(board.Id, board.WorkspaceId!.Value,
                    board.Workspace!.Name, board.Name, board.Notes.Length > 256 ? board.Notes.Substring(0, 256) : board.Notes,
                    board.CreatedAt, board.ArchivedAt, board.Tasks.Count(task => !task.IsArchived)))
                .ToListAsync(cancellationToken);

            var sliced = Slice(items, read.PageSize,
                board => new(board.Id, JsonSerializer.Serialize(new[] { board.WorkspaceName, board.Name })), count);

            return (backward ? (IReadOnlyList<AgendaBoardSummaryDto>)sliced.Items.Reverse().ToArray() : sliced.Items,
                sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts);
        }, cancellationToken, includeWorkspaceRevisions: true);

    private static IQueryable<BoardEntity> BeforeStandardAgendaBoards(
        IQueryable<BoardEntity> boards,
        long id,
        string workspaceName,
        string boardName,
        string collation) => boards.Where(board =>
            string.Compare(EF.Functions.Collate(PagingTextFunctions.Fold(board.Workspace!.Name), collation), PagingTextFunctions.Fold(workspaceName)) < 0 ||
            EF.Functions.Collate(PagingTextFunctions.Fold(board.Workspace.Name), collation) == PagingTextFunctions.Fold(workspaceName) &&
                string.Compare(EF.Functions.Collate(PagingTextFunctions.Fold(board.Name), collation), PagingTextFunctions.Fold(boardName)) < 0 ||
            EF.Functions.Collate(PagingTextFunctions.Fold(board.Workspace.Name), collation) == PagingTextFunctions.Fold(workspaceName) &&
                EF.Functions.Collate(PagingTextFunctions.Fold(board.Name), collation) == PagingTextFunctions.Fold(boardName) && board.Id < id);
}
