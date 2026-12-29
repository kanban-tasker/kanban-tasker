using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public interface IClientBoardPageReader
{
    Task<PageDto<BoardSummaryDto>> ReadBoardsPageAsync(int workspaceId, PageRequest page,
        DiscoveryPageFilters filters, CancellationToken cancellationToken, ClientBillingAccountContext account,
        int? anchorBoardId = null, int? beforeBoardId = null);

    Task<BoardMetadataDto> ReadBoardMetadataAsync(int workspaceId, int boardId,
        CancellationToken cancellationToken, ClientBillingAccountContext account);

    Task<PageDto<TaskActivityEntryDto>> ReadActivityPageAsync(int workspaceId, int taskId, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account, int? anchorActivityId = null,
        int? beforeActivityId = null);
}
