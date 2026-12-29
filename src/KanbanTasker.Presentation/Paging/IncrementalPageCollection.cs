using System.Collections.ObjectModel;
using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Paging;

/// <summary>
/// UI-thread owned incremental results. A reset is a new account/workspace/query ownership
/// boundary; responses from an earlier boundary can never publish, even if HTTP ignores cancellation.
/// </summary>
public sealed class IncrementalPageCollection<T, TKey> : Observable, IDisposable where TKey : notnull
{
    private readonly Func<T, TKey> _identity;
    private readonly Func<Exception, string> _describeError;
    private readonly bool _automaticallyRefreshChangedCollection;
    private readonly Func<Exception, bool>? _requiresOwnerRecovery;
    private Func<string?, CancellationToken, Task<PageDto<T>>>? _read;
    private Func<bool>? _isOwnerCurrent;
    private CancellationTokenSource? _request;
    private long _generation;
    private string? _cursor;
    private string? _collectionVersion;
    private long? _totalCount;
    private PageCountsDto? _counts;
    private bool _hasLoaded;
    private bool _isLoading;
    private bool _requiresRefresh;
    private bool _automaticRefreshUsed;
    private bool _disposed;
    private bool _isAccessDenied;
    private bool _isAnchoredWindow;
    private string _error = string.Empty;
    private HttpStatusCode? _errorStatusCode;

    public IncrementalPageCollection(Func<T, TKey> identity, Func<Exception, string>? describeError = null,
        bool automaticallyRefreshChangedCollection = true, Func<Exception, bool>? requiresOwnerRecovery = null)
    {
        _identity = identity;
        _describeError = describeError ?? (_ => "Could not load more results. Try again.");
        _automaticallyRefreshChangedCollection = automaticallyRefreshChangedCollection;
        _requiresOwnerRecovery = requiresOwnerRecovery;
    }

    public ObservableCollection<T> Items { get; } = [];
    public bool IsLoading => _isLoading;
    public bool HasMore => !_hasLoaded || _cursor is not null;
    public bool CanLoadMore => !_disposed && _read is not null && !_isLoading && !_requiresRefresh && HasMore;
    public bool RequiresRefresh => _requiresRefresh;
    public bool IsComplete => _hasLoaded && _cursor is null && !_requiresRefresh;
    public long? TotalCount => _totalCount;
    public string? CollectionVersion => _collectionVersion;
    public PageCountsDto? Counts => _counts;
    public string Error => _error;
    public HttpStatusCode? ErrorStatusCode => _errorStatusCode;
    public bool HasError => !string.IsNullOrEmpty(_error);
    public bool HasStatus => IsLoading || HasError || HasEarlierResults;
    public bool IsAccessDenied => _isAccessDenied;
    public bool IsAnchoredWindow => _isAnchoredWindow;
    public bool HasEarlierResults => IsAnchoredWindow && !(IsComplete && TotalCount == Items.Count);

    public void Reset(
        Func<string?, CancellationToken, Task<PageDto<T>>> read,
        Func<bool>? isOwnerCurrent = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CancelCurrentRequest();
        _read = read;
        _isOwnerCurrent = isOwnerCurrent;
        _cursor = null;
        _collectionVersion = null;
        _totalCount = null;
        _counts = null;
        _hasLoaded = false;
        _requiresRefresh = false;
        _automaticRefreshUsed = false;
        _isAccessDenied = false;
        _isAnchoredWindow = false;
        _error = string.Empty;
        _errorStatusCode = null;
        Items.Clear();
        NotifyState();
    }

    public Task LoadMoreAsync() => CanLoadMore ? LoadAsync(replace: false) : Task.CompletedTask;

    public void CancelPendingRead()
    {
        CancelCurrentRequest();
        NotifyState();
    }

    public void Clear()
    {
        CancelCurrentRequest();
        _read = null;
        _isOwnerCurrent = null;
        _cursor = null;
        _collectionVersion = null;
        _totalCount = null;
        _counts = null;
        _hasLoaded = false;
        _requiresRefresh = false;
        _automaticRefreshUsed = false;
        _isAccessDenied = false;
        _isAnchoredWindow = false;
        _error = string.Empty;
        _errorStatusCode = null;
        Items.Clear();
        NotifyState();
    }

    /// <summary>Explicit refresh keeps displayed rows until a valid first page is ready.</summary>
    public Task RefreshAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_read is null) return Task.CompletedTask;
        CancelCurrentRequest();
        _automaticRefreshUsed = false;
        _requiresRefresh = false;
        return LoadAsync(replace: true);
    }

    private async Task LoadAsync(bool replace)
    {
        var generation = _generation;
        var read = _read!;
        var request = new CancellationTokenSource();
        _request = request;
        _isLoading = true;
        _error = string.Empty;
        _errorStatusCode = null;
        NotifyState();

        try
        {
            var cursor = replace ? null : _cursor;
            var page = await ReadWithOneRefreshAsync(read, cursor, request.Token,
                () => IsCurrent(generation, request));
            if (!IsCurrent(generation, request)) return;
            Publish(page.Page, replace || page.Refreshed, page.Refreshed ? null : cursor);
        }
        catch (Exception) when (!IsCurrent(generation, request)) { }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is KanbanApiException api && IsChangedCollection(api) || _requiresOwnerRecovery?.Invoke(ex) == true)
        {
            _requiresRefresh = true;
            _errorStatusCode = (ex as KanbanApiException)?.StatusCode;
            _error = "These results changed. Refresh to see the latest items.";
        }
        catch (KanbanApiException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            or HttpStatusCode.PaymentRequired or HttpStatusCode.NotFound)
        {
            _isAccessDenied = true;
            _isAnchoredWindow = false;
            _requiresRefresh = true;
            _cursor = null;
            _collectionVersion = null;
            _totalCount = null;
            _counts = null;
            Items.Clear();
            _errorStatusCode = ex.StatusCode;
            _error = _describeError(ex);
        }
        catch (Exception ex)
        {
            _errorStatusCode = (ex as KanbanApiException)?.StatusCode;
            _error = _describeError(ex);
        }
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

    private async Task<(PageDto<T> Page, bool Refreshed)> ReadWithOneRefreshAsync(
        Func<string?, CancellationToken, Task<PageDto<T>>> read,
        string? cursor,
        CancellationToken cancellationToken,
        Func<bool> isCurrent)
    {
        try
        {
            return (await read(cursor, cancellationToken), false);
        }
        catch (KanbanApiException ex) when (IsChangedCollection(ex) && _automaticallyRefreshChangedCollection && !_automaticRefreshUsed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!isCurrent()) throw new OperationCanceledException();
            _automaticRefreshUsed = true;
            return (await read(null, cancellationToken), true);
        }
    }

    private void Publish(PageDto<T> page, bool replace, string? requestedCursor)
    {
        if (string.IsNullOrEmpty(page.CollectionVersion)
            || page.TotalCount < 0
            || page.Counts is { ActiveCount: < 0 } or { ArchivedCount: < 0 }
            || page.NextCursor is not null && string.IsNullOrWhiteSpace(page.NextCursor)
            || (page.NextCursor is not null && page.NextCursor == requestedCursor)
            || (!replace && _hasLoaded && page.CollectionVersion != _collectionVersion))
        {
            _requiresRefresh = true;
            _error = "These results changed. Refresh to see the latest items.";
            return;
        }

        var identities = replace ? new HashSet<TKey>() : Items.Select(_identity).ToHashSet();
        var incoming = page.Items.Where(item => identities.Add(_identity(item))).ToList();
        if (replace) ReplaceItems(incoming);
        else foreach (var item in incoming) Items.Add(item);

        _cursor = page.NextCursor;
        _collectionVersion = page.CollectionVersion;
        _totalCount = page.TotalCount ?? (replace ? null : _totalCount);
        _counts = page.Counts ?? (replace ? null : _counts);
        _isAnchoredWindow = page.IsAnchoredWindow;
        _hasLoaded = true;
        _isAccessDenied = false;
        _requiresRefresh = false;
    }

    private void ReplaceItems(IReadOnlyList<T> incoming)
    {
        // Move/replace individually rather than Reset so controls can retain selection and scroll anchors.
        // Detailed editors are separate owners and must never save these summary rows as full models.
        for (var index = 0; index < incoming.Count; index++)
        {
            var key = _identity(incoming[index]);
            var currentIndex = -1;
            for (var scan = index; scan < Items.Count; scan++)
            {
                if (EqualityComparer<TKey>.Default.Equals(_identity(Items[scan]), key))
                {
                    currentIndex = scan;
                    break;
                }
            }

            if (currentIndex < 0) Items.Insert(index, incoming[index]);
            else
            {
                if (currentIndex != index) Items.Move(currentIndex, index);
                if (!EqualityComparer<T>.Default.Equals(Items[index], incoming[index])) Items[index] = incoming[index];
            }
        }

        while (Items.Count > incoming.Count) Items.RemoveAt(Items.Count - 1);
    }

    private bool IsCurrent(long generation, CancellationTokenSource request) =>
        !_disposed && generation == _generation && ReferenceEquals(_request, request)
        && !request.IsCancellationRequested && (_isOwnerCurrent?.Invoke() ?? true);

    private static bool IsChangedCollection(KanbanApiException exception) =>
        exception.StatusCode == HttpStatusCode.Conflict && exception.Code == "paging_collection_changed";

    private void CancelCurrentRequest()
    {
        _generation++;
        _request?.Cancel();
        _request = null;
        _isLoading = false;
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(IsLoading));
        OnPropertyChanged(nameof(HasMore));
        OnPropertyChanged(nameof(CanLoadMore));
        OnPropertyChanged(nameof(RequiresRefresh));
        OnPropertyChanged(nameof(IsComplete));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(CollectionVersion));
        OnPropertyChanged(nameof(Counts));
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(ErrorStatusCode));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(HasStatus));
        OnPropertyChanged(nameof(IsAccessDenied));
        OnPropertyChanged(nameof(IsAnchoredWindow));
        OnPropertyChanged(nameof(HasEarlierResults));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelCurrentRequest();
        _read = null;
        _isOwnerCurrent = null;
        Items.Clear();
        NotifyState();
    }
}
