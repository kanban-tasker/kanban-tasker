using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public interface IClientListCatalogReader
{
    Task<bool> SupportsCatalogAsync(int workspaceId, ClientBillingAccountContext account, CancellationToken cancellationToken);

    Task<PageDto<TaskListSummaryDto>> ReadCatalogAsync(int workspaceId, DiscoveryPageFilters filters,
        PageRequest page, ClientBillingAccountContext account, CancellationToken cancellationToken,
        int? anchorListId = null, int? beforeListId = null);

    Task<TaskListMetadataDto> ReadMetadataAsync(int workspaceId, int listId,
        ClientBillingAccountContext account, CancellationToken cancellationToken);
}
