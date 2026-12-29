using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    private HttpStatusCode? _boardLoadErrorStatusCode;

    public bool HasBoardCooldownNotice => UsesTaskPages && !BoardTaskPages.IsAccessDenied
        && BoardTaskPages.RetryNotBefore is not null
        && (BoardTaskPages.IsReadCooldownActive || _boardLoadErrorStatusCode == HttpStatusCode.TooManyRequests
            || BoardTaskPages.Catalog.ErrorStatusCode == HttpStatusCode.TooManyRequests
            || BoardTaskPages.Columns.Any(column => column.Tasks.ErrorStatusCode == HttpStatusCode.TooManyRequests));
    public bool CanRetryBoardRead => !IsLoading && !BoardTaskPages.IsReadCooldownActive;
    public string BoardCooldownMessage => !HasBoardCooldownNotice ? string.Empty
        : (BoardTaskPages.IsReadCooldownActive
            ? $"Requests are temporarily limited. Retry after {BoardTaskPages.RetryNotBefore!.Value.ToLocalTime():T}."
            : "Requests were temporarily limited. You can refresh the board now.")
          + (BoardColumns.Any(column => column.Cards.Count > 0) ? " Loaded cards are kept." : string.Empty);
    public string BoardVisibleLoadError => HasBoardCooldownNotice && _boardLoadErrorStatusCode == HttpStatusCode.TooManyRequests
        ? string.Empty : LoadErrorMessage;
    public string BoardVisiblePagingError => HasBoardCooldownNotice && BoardTaskPages.Catalog.ErrorStatusCode == HttpStatusCode.TooManyRequests
        ? string.Empty : BoardPagingError;
    public string BoardFeedbackMessage => string.Join(Environment.NewLine,
        new[] { BoardVisibleLoadError, BoardVisiblePagingError, BoardCooldownMessage }
            .Where(message => !string.IsNullOrWhiteSpace(message)).Distinct());

    private void SetBoardLoadFailure(string message, Exception exception) =>
        SetBoardLoadError(message, (exception as KanbanApiException)?.StatusCode);

    private void SetBoardLoadError(string message, HttpStatusCode? statusCode)
    {
        var statusChanged = _boardLoadErrorStatusCode != statusCode;
        _boardLoadErrorStatusCode = statusCode;
        var messageChanged = SetProperty(ref _loadErrorMessage, message, nameof(LoadErrorMessage));
        if (messageChanged)
        {
            OnPropertyChanged(nameof(HasLoadError));
            OnPropertyChanged(nameof(CanUseBoard));
            OnPropertyChanged(nameof(CanReorderCards));
        }
        if (messageChanged || statusChanged) NotifyBoardCooldownFeedback();
    }

    // A view-owned deadline wakeup only updates presentation/command availability.
    // It never retries a read, clears a failed result, or replenishes cursor recovery.
    public void NotifyBoardCooldownTimeChanged() => NotifyBoardCooldownFeedback();

    private void NotifyBoardCooldownFeedback()
    {
        var shared = HasBoardCooldownNotice;
        foreach (var state in BoardTaskPages.Columns)
            if (_pagedColumns.TryGetValue(BoardTaskPageCollection.ColumnIdentity(state.Summary), out var column))
                column.SharePagingErrorWithBoard(shared && state.Tasks.ErrorStatusCode == HttpStatusCode.TooManyRequests);
        RefreshBoardTaskPagesCommand?.NotifyCanExecuteChanged();
        ShowFirstBoardColumnsCommand?.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasBoardCooldownNotice));
        OnPropertyChanged(nameof(CanRetryBoardRead));
        OnPropertyChanged(nameof(BoardCooldownMessage));
        OnPropertyChanged(nameof(BoardVisibleLoadError));
        OnPropertyChanged(nameof(BoardVisiblePagingError));
        OnPropertyChanged(nameof(BoardFeedbackMessage));
    }
}
