using KanbanTasker.Application.Paging;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.DelegatedAccess;

public sealed record DelegatedBoardDetails(BoardMetadataDto Board,
    IReadOnlyList<ConfiguredColumnDto> Columns, string? NextCursor);

public interface IDelegatedBoardQueries
{
    Task<PageDto<BoardSummaryDto>> ListAsync(
        DelegatedExecutionContext context,
        int workspaceId,
        PageRequest page,
        CancellationToken cancellationToken);

    Task<DelegatedBoardDetails> GetAsync(
        DelegatedExecutionContext context,
        int workspaceId,
        int boardId,
        PageRequest page,
        CancellationToken cancellationToken);
}

public sealed class DelegatedBoardQueries(
    DelegatedAuthorizationService authorization,
    IWorkspaceAccessService workspaceAccess,
    PagedCollectionService collections,
    DelegatedReadPaging paging) : IDelegatedBoardQueries
{
    public async Task<PageDto<BoardSummaryDto>> ListAsync(
        DelegatedExecutionContext context,
        int workspaceId,
        PageRequest page,
        CancellationToken cancellationToken)
    {
        await AuthorizeWorkspaceAsync(context, workspaceId, cancellationToken);
        var binding = paging.Read(context, "boards", workspaceId, string.Empty, page.PageSize, page.Cursor);
        var collectionPage = new PageRequest { PageSize = page.PageSize, Cursor = binding.CollectionCursor };

        var result = await collections.GetBoardsAsync(
            context.UserProfileId, workspaceId, collectionPage, includeArchived: false, cancellationToken);

        return result with
        {
            NextCursor = result.NextCursor is { } cursor ? paging.NextCollection(binding, cursor) : null
        };
    }

    public async Task<DelegatedBoardDetails> GetAsync(
        DelegatedExecutionContext context,
        int workspaceId,
        int boardId,
        PageRequest page,
        CancellationToken cancellationToken)
    {
        await AuthorizeWorkspaceAsync(context, workspaceId, cancellationToken);

        var binding = paging.Read(context, "board-columns", workspaceId,
            boardId.ToString(System.Globalization.CultureInfo.InvariantCulture), page.PageSize, page.Cursor);
        var board = await collections.GetBoardMetadataAsync(
            context.UserProfileId, workspaceId, boardId, cancellationToken);

        // Unlike GetColumnsAsync, this existing read-only path never provisions
        // defaults. Empty boards remain empty and large boards stay paged.
        var columns = await collections.GetConfiguredColumnsAsync(context.UserProfileId, workspaceId,
            boardId, null, new PageRequest { PageSize = page.PageSize, Cursor = binding.CollectionCursor },
            cancellationToken);

        return new(board, columns.Items,
            columns.NextCursor is { } cursor ? paging.NextCollection(binding, cursor) : null);
    }

    private async Task AuthorizeWorkspaceAsync(
        DelegatedExecutionContext context,
        int workspaceId,
        CancellationToken cancellationToken)
    {
        await authorization.AuthorizeAsync(context, DelegatedScopes.Read, workspaceId, cancellationToken);
        var session = await workspaceAccess.GetWorkspaceAsync(workspaceId, cancellationToken);

        // Catch incorrect host identity wiring instead of combining two principals.
        if (session.UserProfileId != context.UserProfileId || session.WorkspaceId != workspaceId)
        {
            throw new DelegatedAccessDeniedException();
        }
    }
}
