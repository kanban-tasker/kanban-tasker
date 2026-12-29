using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public interface IClientAiContextPageReader
{
    bool UsesCloudContextPaging { get; }

    Task<PageDto<BoardSummaryDto>> ReadContextOptionsAsync(int workspaceId, string query, PageRequest page,
        ClientBillingAccountContext account, CancellationToken cancellationToken,
        int? anchorBoardId = null, int? beforeBoardId = null);
}
