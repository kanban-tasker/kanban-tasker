using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Paging;

public sealed partial class PagedCollectionService
{
    public async Task<PageDto<BoardColumnSummaryDto>> GetBoardColumnsAsync(int accountId, int workspaceId, int boardId,
        TaskSearchOptions filters, PageRequest page, CancellationToken cancellationToken, BoardColumnPageAnchor? anchor = null)
    {
        RequireResourceId(boardId);
        filters.BoardId = boardId;
        if (!string.IsNullOrEmpty(filters.Column) || filters.ColumnGroup is not null || filters.AnchorTaskId is not null || filters.BeforeTaskId is not null)
            throw new CollectionPageException("paging_request_invalid", "Column discovery cannot be constrained to another column or task anchor.");
        ValidateTaskFilters(filters);
        if (anchor is { AnchorColumnId: null, AnchorGroupKey: null }) anchor = null;
        if (anchor is not null && (anchor.AnchorColumnId is <= 0 || anchor.AnchorGroupKey?.Length > 500
            || anchor.AnchorColumnId.HasValue == (anchor.AnchorGroupKey is not null)
            || anchor.AnchorGroupKey is not null && string.IsNullOrWhiteSpace(anchor.AnchorGroupKey)))
            throw new CollectionPageException("paging_request_invalid", "Choose one configured column or orphan group anchor.");
        object binding = anchor is null ? filters : new { filters, anchor };
        var result = await ReadAsync(accountId, workspaceId, "board-columns", binding, page,
            read => repository.ReadBoardColumnsAsync(read, boardId, filters, cancellationToken, anchor));
        return result with { IsAnchoredWindow = anchor is not null };
    }
}
