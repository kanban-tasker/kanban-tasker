using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Paging;

public sealed partial class PagedCollectionService
{
    public Task<PageDto<AgendaBoardSummaryDto>> GetAgendaBoardsAsync(int accountId, AgendaQuery query,
        PageRequest page, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(query.Scope) || (query.Scope == AgendaScope.Current && query.WorkspaceId is not > 0)
            || (query.Query?.Length ?? 0) > 500)
            throw new CollectionPageException("paging_request_invalid", "An authorized agenda scope and valid search query are required.");
        var search = query.Query?.Trim() ?? string.Empty;
        var workspaceId = query.Scope == AgendaScope.Current ? query.WorkspaceId!.Value : 0;
        return ReadAsync(accountId, workspaceId, "agenda-boards", new { query.Scope, Query = search }, page,
            read => repository.ReadAgendaBoardsAsync(read, new AgendaBoardsQuery { Query = search }, cancellationToken));
    }

    private async Task<PageDto<AgendaBoardSummaryDto>> GetStandardAgendaBoardChoicesAsync(int accountId,
        AgendaBoardsQuery query, PageRequest page, CancellationToken cancellationToken)
    {
        if (query.AnchorBoardId is null && query.BeforeBoardId is null)
            return await GetAgendaBoardsAsync(accountId, new AgendaQuery
                { Scope = query.Scope, WorkspaceId = query.WorkspaceId, Query = query.Query }, page, cancellationToken);
        if (!Enum.IsDefined(query.Scope) || query.Scope == AgendaScope.Current && query.WorkspaceId is not > 0 ||
            (query.Query?.Length ?? 0) > 500 || query.AnchorBoardId is <= 0 || query.BeforeBoardId is <= 0 ||
            query.AnchorBoardId.HasValue && query.BeforeBoardId.HasValue ||
            string.IsNullOrWhiteSpace(query.CollectionVersion) || query.CollectionVersion.Length > 256)
            throw new CollectionPageException("paging_request_invalid", "A matching collection version and authorized board anchor are required.");
        var normalized = new AgendaBoardsQuery
        {
            Scope = query.Scope, WorkspaceId = query.Scope == AgendaScope.Current ? query.WorkspaceId : null,
            Query = query.Query?.Trim() ?? string.Empty, CollectionVersion = query.CollectionVersion,
            AnchorBoardId = query.AnchorBoardId, BeforeBoardId = query.BeforeBoardId
        };
        var result = await ReadAsync(accountId, normalized.WorkspaceId ?? 0, "agenda-boards-window", normalized, page,
            read => repository.ReadAgendaBoardsAsync(read with { ExpectedVersion = normalized.CollectionVersion }, normalized, cancellationToken));
        return result with { IsAnchoredWindow = true };
    }
}
