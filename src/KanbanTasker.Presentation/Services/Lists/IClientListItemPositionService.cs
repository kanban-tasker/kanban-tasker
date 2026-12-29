using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public interface IClientListItemPositionService
{
    /// <summary>Moves within the complete authorized order, retaining account ownership throughout dispatch.</summary>
    Task MoveOneStepAsync(int workspaceId, int listId, int itemId, int direction, string collectionVersion,
        ClientBillingAccountContext account, CancellationToken cancellationToken);
}
