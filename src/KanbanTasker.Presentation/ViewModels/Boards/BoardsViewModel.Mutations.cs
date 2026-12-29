using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardsViewModel
{
    private readonly BoardMutationCoordinator _boardMutations = new();

    private OwnedBoardMutation CaptureBoardMutation()
    {
        var owner = CaptureBoardLoadOwner();
        var workspace = _workspaceSelectionService.CurrentWorkspaceId
            ?? throw new OperationCanceledException("Select a workspace before changing boards.");
        bool Current() => IsBoardLoadOwnerCurrent(owner) && _workspaceSelectionService.CurrentWorkspaceId == workspace;
        if (owner.Mode == WorkspaceDataMode.Cloud)
        {
            if (_boardReadService is not IClientBoardMutationSession remote)
                throw new OperationCanceledException("The cloud board writer is unavailable.");
            return new(workspace, Current, null, remote, owner.Account);
        }
        return new(workspace, Current, LocalTaskScope.CaptureBoards(_boardServices, workspace), null, null);
    }
}
