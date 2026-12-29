using System.Collections.ObjectModel;
using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Paging;

/// <summary>Retains one page and revision-bound cursor bookmarks; editable details have separate owners.</summary>
public sealed class BoundedPageCollection<T, TKey>(Func<T, TKey> identity,
    Func<PageDto<T>, bool>? isCompleteLegacyPage = null) : Observable, IDisposable where TKey : notnull
{
    public const int MaximumRetainedRows = 200;
    public const int MaximumRetainedBookmarks = 128;
    public const int MaximumCursorLength = 4096;
    private Func<string?, CancellationToken, Task<PageDto<T>>>? _read;
    private Func<bool>? _ownsQuery;
    private CancellationTokenSource? _request;
    private readonly List<string?> _bookmarks = [null];
    private long _generation;
    private int _pageIndex = -1;
    private int _bookmarkStartIndex;
    private string? _nextCursor;
    private bool _automaticRefreshUsed;
    private bool _disposed;
    private bool _isLoading;
    private bool _requiresRefresh;
    private bool _isAccessDenied;
    private bool _isAnchoredWindow;
    private string? _collectionVersion;
    private long? _totalCount;
    private PageCountsDto? _counts;
    private string _error = string.Empty;

    public ObservableCollection<T> Items { get; } = [];
    public bool IsLoading => _isLoading;
    public bool HasMore => _pageIndex < 0 || _nextCursor is not null;
    public bool CanLoadMore => CanNavigate && HasMore;
    public bool CanLoadPrevious => CanNavigate && _pageIndex > _bookmarkStartIndex;
    private bool CanNavigate => !_disposed && _read is not null && !_isLoading && !_requiresRefresh;
    public bool RequiresRefresh => _requiresRefresh;
    public bool IsAtEndOfResults => _pageIndex >= 0 && _nextCursor is null && !_requiresRefresh;
    public bool IsComplete => IsAtEndOfResults && _pageIndex == 0 && !_isAnchoredWindow;
    public bool HasEvictedEarlierBookmarks => _bookmarkStartIndex > 0;
    public int RetainedBookmarkCount => _bookmarks.Count;
    public int WindowNumber => _pageIndex + 1;
    public long? TotalCount => _totalCount;
    public string? CollectionVersion => _collectionVersion;
    public PageCountsDto? Counts => _counts;
    public bool IsAnchoredWindow => _isAnchoredWindow;
    public bool IsAccessDenied => _isAccessDenied;
    public string Error => _error;
    public bool HasError => _error.Length != 0;
    public bool HasPagingStatus => IsLoading || HasError || _read is not null && !IsComplete;
    public string NavigationStatus => _pageIndex < 0 ? (_isLoading ? "Loading the first window." : "No window loaded. Refresh or return to the start.")
        : $"Window {WindowNumber:N0}{(_isAnchoredWindow ? " from your refreshed position" : " from the start")}. "
          + (HasMore ? "Next opens later results. " : "End of results. ")
          + (_pageIndex > _bookmarkStartIndex ? "Previous returns to the earlier retained window. " : string.Empty)
          + (HasEvictedEarlierBookmarks ? "Older window links were released. Use Start to revisit earlier results." : "Start returns to the beginning.");

    public void Reset(Func<string?, CancellationToken, Task<PageDto<T>>> read, Func<bool>? isOwnerCurrent = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Clear();
        _read = read;
        _ownsQuery = isOwnerCurrent;
        NotifyState();
    }

    public void Clear()
    {
        CancelCurrentRequest();
        _read = null;
        _ownsQuery = null;
        _bookmarks.Clear();
        _bookmarks.Add(null);
        _pageIndex = -1;
        _bookmarkStartIndex = 0;
        _nextCursor = null;
        _collectionVersion = null;
        _totalCount = null;
        _counts = null;
        _requiresRefresh = false;
        _automaticRefreshUsed = false;
        _isAccessDenied = false;
        _isAnchoredWindow = false;
        _error = string.Empty;
        Items.Clear();
        NotifyState();
    }

    public void CancelPendingRead() { CancelCurrentRequest(); NotifyState(); }
    public Task LoadMoreAsync() => CanLoadMore ? LoadAsync(_pageIndex + 1, _nextCursor, false) : Task.CompletedTask;
    public Task LoadPreviousAsync() => CanLoadPrevious ? LoadAsync(_pageIndex - 1, _bookmarks[_pageIndex - 1 - _bookmarkStartIndex], false) : Task.CompletedTask;
    public Task RefreshAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_read is null) return Task.CompletedTask;
        CancelCurrentRequest();
        _automaticRefreshUsed = false;
        _requiresRefresh = false;
        return LoadAsync(0, null, true);
    }

    private async Task LoadAsync(int targetIndex, string? cursor, bool refresh)
    {
        var generation = _generation;
        var read = _read!;
        var request = new CancellationTokenSource();
        _request = request;
        _isLoading = true;
        _error = string.Empty;
        NotifyState();
        bool Current() => !_disposed && generation == _generation && ReferenceEquals(_request, request)
            && !request.IsCancellationRequested && (_ownsQuery?.Invoke() ?? true);
        try
        {
            PageDto<T> page;
            try { page = await read(cursor, request.Token); }
            catch (KanbanApiException ex) when (Changed(ex) && !_automaticRefreshUsed && Current())
            {
                request.Token.ThrowIfCancellationRequested();
                _automaticRefreshUsed = true;
                page = await read(null, request.Token);
                refresh = true;
                targetIndex = 0;
                cursor = null;
            }
            if (Current()) Publish(page, targetIndex, cursor, refresh);
        }
        catch (Exception) when (!Current()) { }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (KanbanApiException ex) when (Changed(ex)) { MarkChanged(); }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.BadRequest && ex.Code == "paging_cursor_invalid")
        {
            _requiresRefresh = true;
            _error = "This window link expired or is no longer supported. Refresh or return to the start.";
        }
        catch (KanbanApiException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            or HttpStatusCode.PaymentRequired or HttpStatusCode.NotFound)
        {
            ClearDeniedWindow();
        }
        catch (Exception) { _error = "Could not open this window. Try again, or refresh the results."; }
        finally
        {
            if (ReferenceEquals(_request, request))
            {
                _request = null;
                _isLoading = false;
                NotifyState();
            }
            request.Dispose();
        }
    }

    private void Publish(PageDto<T> page, int targetIndex, string? cursor, bool refresh)
    {
        if (!ValidPage(page, targetIndex, cursor, refresh)) { MarkChanged(); return; }
        if (refresh)
        {
            _bookmarks.Clear();
            _bookmarks.Add(null);
            _bookmarkStartIndex = 0;
        }
        if (targetIndex == _bookmarkStartIndex + _bookmarks.Count)
        {
            if (_bookmarks.Count == MaximumRetainedBookmarks)
            {
                _bookmarks.RemoveAt(0);
                _bookmarkStartIndex++;
            }
            _bookmarks.Add(cursor);
        }
        ReplaceItems(page.Items);
        _pageIndex = targetIndex;
        _nextCursor = page.NextCursor;
        _collectionVersion = page.CollectionVersion;
        _totalCount = page.TotalCount ?? (refresh ? null : _totalCount);
        _counts = page.Counts ?? (refresh ? null : _counts);
        _isAnchoredWindow = page.IsAnchoredWindow;
        _isAccessDenied = false;
        _requiresRefresh = false;
    }

    private bool ValidPage(PageDto<T> page, int targetIndex, string? cursor, bool refresh)
    {
        var legacy = isCompleteLegacyPage?.Invoke(page) == true;
        return ValidMetadata(page) && (legacy ? page.NextCursor is null : page.Items.Count <= MaximumRetainedRows)
            && ValidContinuation(page, targetIndex, cursor, refresh)
            && (refresh || _pageIndex < 0 || page.CollectionVersion == _collectionVersion)
            && page.Items.Select(identity).Distinct().Count() == page.Items.Count;
    }

    private static bool ValidMetadata(PageDto<T> page) => !string.IsNullOrWhiteSpace(page.CollectionVersion)
        && page.TotalCount is not < 0 && page.Counts is not ({ ActiveCount: < 0 } or { ArchivedCount: < 0 });

    private bool ValidContinuation(PageDto<T> page, int targetIndex, string? cursor, bool refresh) => page.NextCursor is null
        || !string.IsNullOrWhiteSpace(page.NextCursor) && page.NextCursor.Length <= MaximumCursorLength
        && page.NextCursor != cursor && page.Items.Count > 0
        && (refresh || !_bookmarks.Take(targetIndex + 1 - _bookmarkStartIndex).Contains(page.NextCursor));

    private void ReplaceItems(IReadOnlyList<T> rows)
    {
        // Remove evicted rows before insertion so collection observers never see more than one window.
        var incoming = rows.Select(identity).ToHashSet();
        for (var index = Items.Count - 1; index >= 0; index--)
            if (!incoming.Contains(identity(Items[index]))) Items.RemoveAt(index);
        for (var index = 0; index < rows.Count; index++)
        {
            var oldIndex = -1;
            for (var scan = index; scan < Items.Count; scan++)
                if (EqualityComparer<TKey>.Default.Equals(identity(Items[scan]), identity(rows[index]))) { oldIndex = scan; break; }
            if (oldIndex < 0) Items.Insert(index, rows[index]);
            else
            {
                if (oldIndex != index) Items.Move(oldIndex, index);
                if (!EqualityComparer<T>.Default.Equals(Items[index], rows[index])) Items[index] = rows[index];
            }
        }
    }

    private void ClearDeniedWindow()
    {
        _isAccessDenied = true;
        _requiresRefresh = true;
        _isAnchoredWindow = false;
        _bookmarks.Clear();
        _bookmarks.Add(null);
        _pageIndex = -1;
        _bookmarkStartIndex = 0;
        _nextCursor = null;
        _collectionVersion = null;
        _totalCount = null;
        _counts = null;
        Items.Clear();
        _error = "These results are unavailable. Refresh or return to the start.";
    }

    private void MarkChanged() { _requiresRefresh = true; _error = "These results changed. Refresh to see the latest items."; }
    private static bool Changed(KanbanApiException ex) => ex.StatusCode == HttpStatusCode.Conflict && ex.Code == "paging_collection_changed";
    private void CancelCurrentRequest() { _generation++; _request?.Cancel(); _request = null; _isLoading = false; }
    private void NotifyState()
    {
        foreach (var name in new[] { nameof(IsLoading), nameof(HasMore), nameof(CanLoadMore), nameof(CanLoadPrevious),
            nameof(RequiresRefresh), nameof(IsComplete), nameof(IsAtEndOfResults), nameof(HasEvictedEarlierBookmarks),
            nameof(RetainedBookmarkCount), nameof(WindowNumber), nameof(TotalCount), nameof(CollectionVersion),
            nameof(Counts), nameof(IsAnchoredWindow), nameof(IsAccessDenied), nameof(Error), nameof(HasError),
            nameof(HasPagingStatus), nameof(NavigationStatus) })
            OnPropertyChanged(name);
    }
    public void Dispose() { if (_disposed) return; Clear(); _disposed = true; NotifyState(); }
}
