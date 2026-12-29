using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Paging;

public sealed partial class PagedCollectionService
{
    public async Task<PageDto<TaskListSummaryDto>> GetListCardsAsync(
        int accountId,
        int workspaceId,
        TaskListItemSearchOptions filters,
        PageRequest page,
        CancellationToken cancellationToken,
        int? anchorListId = null,
        int? beforeListId = null)
    {
        ValidateDiscoverySeek(anchorListId, beforeListId);
        NormalizeListItemFilters(filters);

        object query = beforeListId.HasValue
            ? new { filters, beforeListId }
            : new { filters, anchorListId };
        var result = await ReadAsync(accountId, workspaceId, "list-cards", query, page,
            read => repository.ReadListCardsAsync(read, filters, cancellationToken, anchorListId, beforeListId));

        return result with { IsAnchoredWindow = anchorListId.HasValue || beforeListId.HasValue };
    }
}
