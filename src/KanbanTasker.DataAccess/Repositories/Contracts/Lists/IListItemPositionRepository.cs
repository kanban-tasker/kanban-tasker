using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IListItemPositionRepository
{
    Task<TaskListItemDto> MoveAsync(int accountId, int workspaceId, int listId, int itemId, MoveListItemRequestDto request, CancellationToken cancellationToken);
}
