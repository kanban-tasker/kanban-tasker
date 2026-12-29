using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public interface IClientWorkspacePageReader
{
    Task<PageDto<WorkspaceDto>> ReadPageAsync(
        PageRequest page,
        DiscoveryPageFilters filters,
        CancellationToken cancellationToken = default,
        ClientBillingAccountContext? account = null,
        int? anchorWorkspaceId = null,
        int? beforeWorkspaceId = null);
}
