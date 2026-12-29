using System.Globalization;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Paging;

public sealed class ListItemPositionService(IListItemPositionRepository repository)
{
    public Task<TaskListItemDto> MoveAsync(int accountId, int workspaceId, int listId, int itemId, MoveListItemRequestDto request, CancellationToken cancellationToken)
    {
        if (accountId <= 0 || workspaceId <= 0 || listId <= 0 || itemId <= 0 || request.BeforeItemId is <= 0 || request.AfterItemId is <= 0 ||
            request.BeforeItemId == itemId || request.AfterItemId == itemId ||
            (request.BeforeItemId.HasValue && request.BeforeItemId == request.AfterItemId) ||
            (request.Direction.HasValue && (request.Direction is not (-1 or 1) || request.BeforeItemId.HasValue || request.AfterItemId.HasValue)) ||
            request.CollectionVersion?.Length > 32 || !long.TryParse(request.CollectionVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var revision) || revision < 0)
            throw new CollectionPageException("paging_request_invalid", "The list position request is invalid.");
        return repository.MoveAsync(accountId, workspaceId, listId, itemId, request, cancellationToken);
    }
}
