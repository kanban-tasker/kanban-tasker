using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public async Task<BoardMetadataDto> ReadBoardMetadataAsync(
        int accountId,
        int workspaceId,
        int boardId,
        CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(TimeSpan.FromSeconds(10));
        var revisionScope = RevisionScope(accountId, workspaceId);
        // Read access, revision availability and the board together. The left join preserves
        // the unavailable-revision error even when the requested board is missing.
        var query = from scope in AuthorizedCollectionScopes(db, accountId, workspaceId)
                    join board in db.Boards.Where(b => b.Id == boardId)
                        on (int?)scope equals board.WorkspaceId into boards
                    from board in boards.DefaultIfEmpty()
                    select new
                    {
                        HasRevision = db.CollectionRevisions.Any(revision => revision.Scope == revisionScope),
                        Board = board == null ? null : new BoardMetadataDto(board.Id, board.WorkspaceId, board.Name,
                            board.Notes, board.CreatedAt, board.ArchivedAt)
                    };
        var result = await query.SingleOrDefaultAsync(cancellationToken) ?? throw MissingCollection();
        if (!result.HasRevision) throw RevisionUnavailable();
        return result.Board ?? throw MissingCollection();
    }

    public async Task<TaskListMetadataDto> ReadListMetadataAsync(
        int accountId,
        int workspaceId,
        int listId,
        CancellationToken cancellationToken)
    {
        var result = await ReadAsync(new(accountId, workspaceId, 1, null, null), async db =>
        {
            var items = await db.Lists.AsNoTracking().Where(list => list.Id == listId && list.WorkspaceId == workspaceId)
                .Select(list => new TaskListMetadataDto(list.Id, list.WorkspaceId, list.Name, list.Notes, list.ColorHex, list.IconKey,
                    list.SortOrder, list.CreatedAt, list.UpdatedAt, list.ArchivedAt)).ToListAsync(cancellationToken);
            RequireChild(items.Count == 1);

            return Slice(items, 1, item => new(item.Id), null);
        }, cancellationToken);

        return result.Items[0];
    }
}
