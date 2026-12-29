using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public interface IClientListDetailReader
{
    Task<IReadOnlyList<TaskListDto>> ReadLegacyListsAsync(int workspaceId,
        ClientBillingAccountContext account, CancellationToken cancellationToken);

    Task<TaskListItemDto?> ReadItemAsync(int workspaceId, int listId, int itemId,
        ClientBillingAccountContext account, CancellationToken cancellationToken);
}
