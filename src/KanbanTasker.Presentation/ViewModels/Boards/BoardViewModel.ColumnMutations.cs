using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    public ColumnOrderEditSession CreateColumnOrderEditSession()
    {
        var reader = RequireTaskSession();
        RequireColumnMutationSession();
        var commit = _commitPageOwner;
        var isOwnerCurrent = _isPageOwnerCurrent;
        return new(reader, _pageWorkspaceId, Board.ID, _pageAccount!,
            () => UsesTaskPages && ReferenceEquals(commit, _commitPageOwner) && isOwnerCurrent?.Invoke() == true);
    }

    public Task<bool> SaveColumnOrderAsync(ColumnOrderEditSession editor) => ExecuteColumnMutationAsync(
        session => session.ReorderOwnedColumnsAsync(_pageWorkspaceId, Board.ID, editor.BuildRequest(), CancellationToken.None, _pageAccount!));

    public Task<bool> CreatePagedColumnAsync() => ExecuteColumnMutationAsync(session => session.WriteOwnedColumnAsync(
        _pageWorkspaceId, Board.ID, new(new() { BoardId = Board.ID, ColumnName = "New Column", MaxTaskLimit = NewColumnMax },
            BoardTaskPages.Catalog.CollectionVersion ?? throw new InvalidOperationException("Load this board before adding a column.")),
        CancellationToken.None, _pageAccount!));

    public Task<bool> SavePagedColumnAsync(BoardColumnSummaryDto? original, string name, int maximum, string revision)
    {
        if (original is { IsOrphan: true } || original is not null && original.BoardId != Board.ID)
            throw new InvalidOperationException("Choose a configured column from this board.");
        var column = original is null ? new ColumnDto { BoardId = Board.ID } : ToConfiguredColumn(original);
        column.ColumnName = name;
        column.MaxTaskLimit = maximum;
        return ExecuteColumnMutationAsync(session => session.WriteOwnedColumnAsync(_pageWorkspaceId, Board.ID,
            new(column, revision), CancellationToken.None, _pageAccount!), result =>
            {
                if (original is not null && result.Column is not null && original.Name != result.Column.ColumnName)
                {
                    CurrentTask.ApplyColumnRename(original.Name, result.Column.ColumnName);
                    OriginalTask?.ApplyColumnRename(original.Name, result.Column.ColumnName);
                }
            });
    }

    public Task<bool> DeletePagedColumnAsync(BoardColumnSummaryDto column, string revision)
    {
        var editingTask = CurrentTask;
        var editGeneration = _taskEditGeneration;
        return ExecuteColumnMutationAsync(session => session.RemoveOwnedColumnAsync(_pageWorkspaceId, Board.ID, column.Id,
            new(revision, true), CancellationToken.None, _pageAccount!), _ =>
            {
                if (ReferenceEquals(editingTask, CurrentTask) && editGeneration == _taskEditGeneration
                    && string.Equals(CurrentTask.Category, column.Name, StringComparison.OrdinalIgnoreCase))
                    IsPaneOpen = false;
            });
    }

    private async Task<bool> ExecuteColumnMutationAsync(Func<IClientColumnMutationSession, Task<ColumnMutationResultDto>> mutation,
        Action<ColumnMutationResultDto>? apply = null)
    {
        var commit = _commitPageOwner;
        var isOwnerCurrent = _isPageOwnerCurrent;
        try
        {
            var session = RequireColumnMutationSession();
            var result = await mutation(session);
            commit!(() =>
            {
                if (!ReferenceEquals(commit, _commitPageOwner) || isOwnerCurrent?.Invoke() != true)
                    throw new OperationCanceledException("The column owner changed.");
                RequireColumnMutationSession();
                apply?.Invoke(result);
                LoadErrorMessage = string.Empty;
            });
            await RefreshBoardTaskQueryAsync();
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception exception)
        {
            if (UsesTaskPages && ReferenceEquals(commit, _commitPageOwner) && isOwnerCurrent?.Invoke() == true)
                LoadErrorMessage = $"Column changes could not be saved. {exception.Message}";
            return false;
        }
    }

    private IClientColumnMutationSession RequireColumnMutationSession()
    {
        RequireTaskSession();
        return _cloudPageReader as IClientColumnMutationSession
            ?? throw new InvalidOperationException("The column mutation service is unavailable.");
    }

    private static ColumnDto ToConfiguredColumn(BoardColumnSummaryDto column) => new()
    {
        Id = column.Id, BoardId = column.BoardId, ColumnName = column.Name, Position = column.Position,
        MaxTaskLimit = column.MaxTaskLimit, Width = column.Width, ColorHex = column.ColorHex,
        IsArchive = column.IsArchive, IsCompleted = column.IsCompleted, IsFuture = column.IsFuture
    };
}
