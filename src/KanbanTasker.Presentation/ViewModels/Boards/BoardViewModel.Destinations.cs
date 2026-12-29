using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    private bool _copyResultUnknown;
    private bool _copyInProgress;
    public bool CopyResultUnknown => _copyResultUnknown;

    public BoardDestinationPicker? OpenDestinationPicker(bool lists)
    {
        if (!UsesTaskPages || _cloudPageReader is not IClientBoardDestinationSession reader || _pageAccount is null) return null;
        var account = _pageAccount;
        var workspace = _pageWorkspaceId;
        var board = Board.ID;
        var commit = _commitPageOwner;
        var owner = _isPageOwnerCurrent;
        bool Current() => UsesTaskPages && ReferenceEquals(commit, _commitPageOwner) && owner?.Invoke() == true;
        return new(async (query, page, token) =>
        {
            if (!Current()) throw new OperationCanceledException();
            if (lists)
            {
                var result = await reader.ReadCopyListsAsync(workspace, query, new() { Cursor = page.Cursor, PageSize = 50 }, account, token,
                    page.AnchorTaskId, page.BeforeTaskId);
                return new(result.Items.Select(row => new BoardDestinationChoice(row.Id, row.Name)).ToArray(),
                    result.NextCursor, result.CollectionVersion, result.TotalCount, IsAnchoredWindow: result.IsAnchoredWindow);
            }
            var columns = await reader.ReadMoveColumnsAsync(workspace, board, query, new() { Cursor = page.Cursor, PageSize = 50 }, account, token,
                page.AnchorTaskId, page.BeforeTaskId);
            return new(columns.Items.Select(row => new BoardDestinationChoice(row.Id, row.Name)).ToArray(),
                columns.NextCursor, columns.CollectionVersion, columns.TotalCount, IsAnchoredWindow: columns.IsAnchoredWindow);
        }, Current);
    }

    public async Task ApplyDestinationAsync(BoardDestinationPicker picker, BoardDestinationChoice choice, int taskId, bool lists)
    {
        if (!picker.CanSelect(choice) || !UsesTaskPages || _cloudPageReader is not IClientBoardDestinationSession reader) return;
        if (!lists)
        {
            await MovePagedTaskToStartAsync(taskId, choice.Name, choice.Id);
            return;
        }
        if (_copyResultUnknown || _copyInProgress) return;
        var commit = _commitPageOwner;
        var owner = _isPageOwnerCurrent;
        bool Current() => picker.IsCurrent && ReferenceEquals(commit, _commitPageOwner) && owner?.Invoke() == true;
        try
        {
            _copyInProgress = true;
            await reader.CopyTaskToListAsync(_pageWorkspaceId, taskId, choice.Id, _pageAccount!, CancellationToken.None);
            if (Current()) TaskNavigationStatusMessage = "Task copied to list.";
        }
        catch (KanbanApiException ex) when (ex.StatusCode is { } status && (int)status is >= 400 and < 500 && status != HttpStatusCode.RequestTimeout)
        {
            if (Current()) TaskNavigationStatusMessage = "The task was not copied. " + ex.Message;
        }
        catch (Exception)
        {
            if (!Current()) return;
            _copyResultUnknown = true;
            OnPropertyChanged(nameof(CopyResultUnknown));
            TaskNavigationStatusMessage = "The copy may have completed. Check the destination list before explicitly allowing another copy.";
        }
        finally { _copyInProgress = false; }
    }

    public void AcknowledgeCopyResult(BoardDestinationPicker owner)
    {
        if (!owner.IsCurrent) return;
        _copyResultUnknown = false;
        OnPropertyChanged(nameof(CopyResultUnknown));
        TaskNavigationStatusMessage = "Copy result checked. No copy has been retried automatically.";
    }

    private void ClearPreviousCopyOwner()
    {
        _copyResultUnknown = false;
        OnPropertyChanged(nameof(CopyResultUnknown));
    }
}
