using KanbanTasker.Presentation.Services;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    private readonly BoardMutationCoordinator _boardMutations = new();

    private OwnedBoardMutation CaptureBoardMutation()
    {
        var board = Board;
        var workspace = board.WorkspaceId ?? throw new OperationCanceledException("Select a workspace before changing boards.");
        var cloud = _dataModeService?.IsCloudMode == true || _cloudPageReader is not null;
        var commit = _commitPageOwner;
        var detailCommit = _commitCompleteDetails;
        var current = _isPageOwnerCurrent;
        bool Current() => Board.ID == board.ID && Board.WorkspaceId == workspace &&
            ReferenceEquals(detailCommit, _commitCompleteDetails) &&
            cloud == (_dataModeService?.IsCloudMode == true || _cloudPageReader is not null) &&
            (!cloud || ReferenceEquals(commit, _commitPageOwner) && current?.Invoke() == true);
        if (cloud)
        {
            if (_cloudPageReader is not IClientBoardMutationSession remote || _pageAccount is null || _pageWorkspaceId != workspace)
                throw new OperationCanceledException("Reopen this board before changing it.");
            commit!(() => { });
            return new(workspace, Current, null, remote, _pageAccount);
        }
        return new(workspace, Current, LocalTaskScope.CaptureBoards(_boardServices, workspace), null, null);
    }
}
