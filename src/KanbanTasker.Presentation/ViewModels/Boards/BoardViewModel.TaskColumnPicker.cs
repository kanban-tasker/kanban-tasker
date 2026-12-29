using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    /// <summary>Browse independently of the board's retained viewport and open-card pins.</summary>
    public async Task InitializeTaskColumnPickerAsync(ConfiguredColumnPicker picker)
    {
        if (!UsesTaskPages || !IsPaneOpen || _cloudPageReader is not IClientBoardDestinationSession reader
            || _pageAccount is null) return;
        var account = _pageAccount;
        var workspace = _pageWorkspaceId;
        var board = Board;
        var draft = CurrentTask;
        var generation = _taskEditGeneration;
        var commit = _commitPageOwner;
        var owner = _isPageOwnerCurrent;
        bool Current() => UsesTaskPages && IsPaneOpen && ReferenceEquals(board, Board)
            && ReferenceEquals(draft, CurrentTask) && generation == _taskEditGeneration
            && ReferenceEquals(reader, _cloudPageReader) && account == _pageAccount && workspace == _pageWorkspaceId
            && ReferenceEquals(commit, _commitPageOwner) && owner?.Invoke() == true;
        void Verify() { if (!Current()) throw new OperationCanceledException(); }

        await picker.ResetBoundedAsync(new(workspace, board.ID, account), string.Empty, draft.Category,
            async (query, page, cancellationToken) =>
            {
                Verify();
                var result = await reader.ReadMoveColumnsAsync(workspace, board.ID, query,
                    new() { PageSize = 50, Cursor = page.Cursor }, account, cancellationToken, page.AnchorTaskId, page.BeforeTaskId);
                Verify();
                return result;
            }, async (name, cancellationToken) =>
            {
                Verify();
                var result = await reader.ReadEditorColumnSelectionAsync(workspace, board.ID, name, account, cancellationToken);
                Verify();
                return result;
            }, Current, async (id, cancellationToken) =>
            {
                Verify();
                var result = await reader.ReadEditorColumnByIdAsync(workspace, board.ID, id, account, cancellationToken);
                Verify();
                return result;
            });
    }
}
