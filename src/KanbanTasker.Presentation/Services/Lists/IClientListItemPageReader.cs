using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public interface IClientListItemPageReader
{
    bool IsCloudMode { get; }

    Task<PageDto<TaskListItemDto>> ReadAsync(int workspaceId, int listId, TaskListItemSearchOptions filters,
        PageRequest page, ClientBillingAccountContext account, CancellationToken cancellationToken,
        int? anchorItemId = null, int? beforeItemId = null);
}
