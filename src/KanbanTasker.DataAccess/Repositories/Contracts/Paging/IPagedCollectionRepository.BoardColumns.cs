using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public partial interface IPagedCollectionRepository
{
    Task<CollectionPageResult<BoardColumnSummaryDto>> ReadEffectiveBoardColumnsAsync(
        CollectionPageRead read, int boardId, TaskSearchOptions filters, CancellationToken cancellationToken,
        int? anchorColumnId = null, int? beforeColumnId = null);

    Task<CollectionPageResult<BoardColumnSummaryDto>> ReadBoardColumnsAsync(
        CollectionPageRead read, int boardId, TaskSearchOptions filters, CancellationToken cancellationToken,
        BoardColumnPageAnchor? anchor = null);
}
