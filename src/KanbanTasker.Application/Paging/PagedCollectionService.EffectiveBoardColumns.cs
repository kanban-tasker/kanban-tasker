using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Paging;

public sealed partial class PagedCollectionService
{
    public async Task<PageDto<BoardColumnSummaryDto>> GetEffectiveBoardColumnsAsync(int accountId,
        int workspaceId, int boardId, TaskSearchOptions filters, PageRequest page,
        CancellationToken cancellationToken, int? anchorColumnId = null, int? beforeColumnId = null)
    {
        RequireResourceId(boardId);
        if (anchorColumnId.HasValue) RequireResourceId(anchorColumnId.Value);
        if (beforeColumnId.HasValue) RequireResourceId(beforeColumnId.Value);
        if (anchorColumnId.HasValue && beforeColumnId.HasValue)
            throw new CollectionPageException("paging_request_invalid", "Choose one configured column seek direction.");
        filters.BoardId = boardId;
        if (!string.IsNullOrEmpty(filters.Column) || filters.ColumnGroup is not null ||
            filters.EffectiveColumnId is not null || filters.AnchorTaskId is not null || filters.BeforeTaskId is not null)
            throw new CollectionPageException("paging_request_invalid", "Column discovery cannot be constrained to a task or another column.");

        ValidateTaskFilters(filters);
        var binding = new { filters, anchorColumnId, beforeColumnId };
        var result = await ReadAsync(accountId, workspaceId, "effective-board-columns", binding, page,
            read => repository.ReadEffectiveBoardColumnsAsync(read, boardId, filters, cancellationToken, anchorColumnId, beforeColumnId));
        return result with { IsAnchoredWindow = anchorColumnId.HasValue || beforeColumnId.HasValue };
    }
}
