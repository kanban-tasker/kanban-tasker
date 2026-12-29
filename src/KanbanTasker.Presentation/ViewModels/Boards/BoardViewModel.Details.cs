using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    private Func<CancellationToken, Task<BoardDto>>? _readCompleteDetails;
    private Action<Action>? _commitCompleteDetails;
    private Task? _pendingDetailsRead;

    public void ConfigureSummaryDetails(
        Func<CancellationToken, Task<BoardDto>> read,
        Action<Action> commit)
    {
        _readCompleteDetails = read;
        _commitCompleteDetails = commit;
    }

    public async Task EnsureCompleteBoardAsync(CancellationToken cancellationToken = default)
    {
        if (Board.HasCompleteDetails) return;
        var read = _pendingDetailsRead ??= ReadCompleteBoardAsync(cancellationToken);
        try { await read; }
        finally
        {
            if (ReferenceEquals(_pendingDetailsRead, read)) _pendingDetailsRead = null;
        }
    }

    private async Task ReadCompleteBoardAsync(CancellationToken cancellationToken)
    {
        if (_readCompleteDetails is null || _commitCompleteDetails is null)
            throw new InvalidOperationException("The board detail reader is unavailable.");

        var id = Board.ID;
        var workspace = Board.WorkspaceId;
        var read = _readCompleteDetails;
        var commit = _commitCompleteDetails;
        var board = Board;
        var mode = _dataModeService?.IsCloudMode;
        var pageOwner = _commitPageOwner;
        var details = await read(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (details.Id != id || details.WorkspaceId != workspace)
            throw new InvalidOperationException("The board detail response does not match this board.");

        if (!ReferenceEquals(read, _readCompleteDetails) || !ReferenceEquals(commit, _commitCompleteDetails) ||
            !ReferenceEquals(board, Board) || mode != _dataModeService?.IsCloudMode || !ReferenceEquals(pageOwner, _commitPageOwner))
            throw new OperationCanceledException("The board owner changed.");
        commit(() => Board = new PresentationBoard(details));
    }
}
