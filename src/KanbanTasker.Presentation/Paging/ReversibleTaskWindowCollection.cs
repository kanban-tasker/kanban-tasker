using System.Collections.ObjectModel;
using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Paging;

public sealed record TaskWindowRead(string? Cursor, int? AnchorTaskId = null, int? BeforeTaskId = null);
public sealed record TaskWindowBookmark(int? TaskId, IReadOnlySet<int> PinnedTaskIds);

/// <summary>A reversible, UI-thread owned task-summary window, not an editable task catalog.</summary>
public class ReversibleTaskWindowCollection<T>(Func<T, int> identity,
    Func<PageDto<T>, bool>? isCompleteLegacyPage = null) : Observable, IDisposable where T : class
{
    public const int MaximumRetainedTasks = 300;
    public const int PageSize = 50;
    private Func<TaskWindowRead, CancellationToken, Task<PageDto<T>>>? _read;
    private Func<bool>? _owner;
    private Func<TaskWindowBookmark?> _bookmark = () => null;
    private CancellationTokenSource? _request;
    private long _generation;
    private bool _disposed;
    private bool _loaded;
    private string? _cursor;
    private int? _forwardAnchor;
    private int _refreshCount;
    private bool _hasMore;
    internal Func<IReadOnlyList<T>, bool>? AcceptPublication { get; set; }

    public ObservableCollection<T> Items { get; } = [];
    public bool IsLoading { get; private set; }
    public bool HasMore => !_loaded || _hasMore;
    public bool HasEarlierResults { get; private set; }
    public bool IsAnchoredWindow => HasEarlierResults;
    public bool CanLoadMore => IsAvailable && HasMore;
    public bool CanLoadPrevious => IsAvailable && HasEarlierResults && Items.Count > 0;
    public bool RequiresRefresh { get; private set; }
    public bool IsComplete => _loaded && !_hasMore && !HasEarlierResults && !RequiresRefresh;
    public bool IsAccessDenied { get; private set; }
    public string? CollectionVersion { get; private set; }
    public long? TotalCount { get; private set; }
    public PageCountsDto? Counts { get; private set; }
    public string Error { get; private set; } = string.Empty;
    public HttpStatusCode? ErrorStatusCode { get; private set; }
    public bool HasError => Error.Length > 0;
    public bool HasStatus => IsLoading || HasError;
    public event EventHandler? WindowChanged;
    public event EventHandler? StateChanged;
    public event EventHandler<BoardTaskReadFailure>? ReadFailed;
    private bool IsAvailable => !_disposed && _read is not null && !IsLoading && !RequiresRefresh;

    public void Reset(Func<TaskWindowRead, CancellationToken, Task<PageDto<T>>> read,
        Func<bool> owner, Func<TaskWindowBookmark?> bookmark, int? origin = null, int retainedCount = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CancelPendingRead();
        _read = read;
        _owner = owner;
        _bookmark = bookmark;
        AcceptPublication = null;
        _forwardAnchor = origin;
        _refreshCount = Math.Clamp(retainedCount, 0, MaximumRetainedTasks);
        _cursor = null;
        _loaded = false;
        _hasMore = false;
        HasEarlierResults = origin.HasValue;
        RequiresRefresh = false;
        IsAccessDenied = false;
        CollectionVersion = null;
        TotalCount = null;
        Counts = null;
        Error = string.Empty;
        ErrorStatusCode = null;
        Items.Clear();
        NotifyState();
    }

    public Task LoadMoreAsync() => CanLoadMore && CanShift(false) ? LoadAsync(false, false) : Task.CompletedTask;
    public Task LoadPreviousAsync() => CanLoadPrevious && CanShift(true) ? LoadAsync(true, false) : Task.CompletedTask;

    /// <summary>Rebind a refreshed owner for the same account, workspace and query without clearing coherent rows.</summary>
    public void Rebind(Func<TaskWindowRead, CancellationToken, Task<PageDto<T>>> read,
        Func<bool> owner, Func<TaskWindowBookmark?> bookmark)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CancelPendingRead();
        _read = read;
        _owner = owner;
        _bookmark = bookmark;
    }

    public void Clear()
    {
        CancelPendingRead();
        _read = null;
        _owner = null;
        _bookmark = () => null;
        AcceptPublication = null;
        _loaded = _hasMore = HasEarlierResults = RequiresRefresh = IsAccessDenied = false;
        _cursor = CollectionVersion = null;
        _forwardAnchor = null;
        _refreshCount = 0;
        TotalCount = null;
        Counts = null;
        Error = string.Empty;
        ErrorStatusCode = null;
        Items.Clear();
        NotifyState();
    }

    public IReadOnlyList<T>? PrepareReceiptProjection(IReadOnlyList<T> rows)
    {
        if (_disposed || !_loaded || _owner?.Invoke() != true || IsAccessDenied
            || rows.Any(row => identity(row) <= 0) || rows.Select(identity).Distinct().Count() != rows.Count) return null;
        return Trim(rows);
    }

    public void ApplyReceiptProjection(IReadOnlyList<T> rows, long countDelta,
        bool headEvicted, bool tailEvicted)
    {
        // The receipt updates local membership only. It does not authorize a new
        // collection revision or cursor, and a late pre-write read must not undo it.
        CancelPendingRead(notify: false);
        var headChanged = FirstIdentity(rows) != FirstIdentity(Items);
        var tailChanged = LastIdentity(rows) != LastIdentity(Items);
        ReplaceItems(rows);
        if (tailEvicted) _hasMore = true;
        if (headEvicted) HasEarlierResults = true;
        if (tailChanged && _hasMore)
        {
            _cursor = null;
            _forwardAnchor = LastIdentity(rows);
        }
        if (headChanged && HasEarlierResults && rows.Count == 0) HasEarlierResults = false;
        if (TotalCount is { } total) TotalCount = Math.Max(0, total + countDelta);
        // The owner publishes after every affected column has been committed.
    }

    public Task RefreshAsync() => RefreshFromAsync(HasEarlierResults ? FirstIdentity(Items) : null);

    /// <summary>One fresh visible window after a changed revision, never an automatic retry loop or full refill.</summary>
    public Task RecoverChangedWindowAsync() => !_disposed && !IsLoading && RequiresRefresh && ErrorStatusCode == HttpStatusCode.Conflict
        && _owner?.Invoke() == true
        ? RefreshFromAsync(_bookmark?.Invoke()?.TaskId, refillRetained: false)
        : Task.CompletedTask;

    public Task RefreshFromAsync(int? origin, bool refillRetained = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_read is null) return Task.CompletedTask;
        CancelPendingRead();
        return LoadAsync(false, true, origin, refillRetained ? Items.Count : 0);
    }

    private async Task LoadAsync(bool preceding, bool refresh, int? refreshOrigin = null, int? refreshCount = null)
    {
        var generation = _generation;
        var operation = refresh ? BoardTaskReadOperation.Refresh : !_loaded ? BoardTaskReadOperation.Initial
            : preceding ? BoardTaskReadOperation.Backward : BoardTaskReadOperation.Forward;
        var request = new CancellationTokenSource();
        _request = request;
        IsLoading = true;
        Error = string.Empty;
        ErrorStatusCode = null;
        NotifyState();
        try
        {
            var projection = !_loaded || refresh
                ? await ReadRefreshAsync(request.Token, refresh ? refreshOrigin : _forwardAnchor, refreshCount ?? _refreshCount)
                : await ReadContinuationAsync(preceding, request.Token);
            if (!IsCurrent(generation, request) || projection is null) return;
            if (AcceptPublication?.Invoke(projection.Rows) == false)
                throw new InvalidOperationException("The visible task or editor position changed while refreshing. Refresh the board.");
            ReplaceItems(projection.Rows);
            _cursor = projection.Cursor;
            _forwardAnchor = projection.ForwardAnchor;
            _hasMore = projection.HasMore;
            HasEarlierResults = projection.HasPrevious;
            CollectionVersion = projection.Version;
            TotalCount = projection.TotalCount ?? TotalCount;
            Counts = projection.Counts ?? Counts;
            _loaded = true;
            RequiresRefresh = false;
            IsAccessDenied = false;
            WindowChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception) when (!IsCurrent(generation, request)) { }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception) when (exception is KanbanApiException
            { StatusCode: HttpStatusCode.Conflict, Code: "paging_collection_changed" }
            || BoardTaskPageCollection.IsInvalidContinuation(exception))
        {
            RequiresRefresh = true;
            ErrorStatusCode = (exception as KanbanApiException)?.StatusCode;
            Error = "These results changed. Refresh to see the latest items.";
            ReportFailure(exception, operation, generation, request);
        }
        catch (KanbanApiException exception) when (exception.StatusCode is HttpStatusCode.Unauthorized
            or HttpStatusCode.PaymentRequired or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            IsAccessDenied = true;
            RequiresRefresh = true;
            _cursor = null;
            _hasMore = false;
            HasEarlierResults = false;
            CollectionVersion = null;
            TotalCount = null;
            Counts = null;
            Items.Clear();
            ErrorStatusCode = exception.StatusCode;
            Error = BoardTaskPageCollection.DescribePageError(exception);
            ReportFailure(exception, operation, generation, request);
        }
        catch (Exception exception)
        {
            ErrorStatusCode = (exception as KanbanApiException)?.StatusCode;
            Error = BoardTaskPageCollection.DescribePageError(exception);
            ReportFailure(exception, operation, generation, request);
        }
        finally
        {
            if (ReferenceEquals(_request, request))
            {
                _request = null;
                IsLoading = false;
                NotifyState();
            }
            request.Dispose();
        }
    }

    private void ReportFailure(Exception exception, BoardTaskReadOperation operation, long generation,
        CancellationTokenSource request)
    {
        if (exception is OperationCanceledException || !IsCurrent(generation, request)) return;
        var category = exception switch
        {
            KanbanApiException { StatusCode: HttpStatusCode.Conflict, Code: "paging_collection_changed" }
                => BoardTaskReadFailureCategory.RevisionChanged,
            KanbanApiException => BoardTaskReadFailureCategory.Api,
            HttpRequestException or KanbanApiUnavailableException or TimeoutException => BoardTaskReadFailureCategory.Transport,
            InvalidOperationException => BoardTaskReadFailureCategory.Validation,
            _ => BoardTaskReadFailureCategory.Unexpected
        };
        var status = exception is KanbanApiException api ? api.StatusCode
            : exception is HttpRequestException transport ? transport.StatusCode : null;
        if (BoardTaskPageCollection.IsInvalidContinuation(exception))
        {
            category = BoardTaskReadFailureCategory.ContinuationRejected;
            status = HttpStatusCode.BadRequest;
        }
        // Diagnostics must never replace the existing read/recovery outcome.
        try { ReadFailed?.Invoke(this, new(operation, category, status)); }
        catch (Exception) { }
    }

    private async Task<Projection?> ReadRefreshAsync(CancellationToken token, int? origin, int retainedCount)
    {
        var initialViewport = _bookmark()?.TaskId;
        var first = await ReadValidatedAsync(new(null, origin), token);
        var rows = first.Items.ToList();
        var cursor = first.NextCursor;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (cursor is not null && rows.Count < retainedCount)
        {
            if (!seen.Add(cursor)) throw new InvalidOperationException("The task continuation did not progress.");
            var page = await ReadValidatedAsync(new(cursor, origin), token, first.CollectionVersion);
            VerifyDistinct(rows, page.Items);
            rows.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        var liveViewport = _bookmark()?.TaskId;
        if (liveViewport is int visible && liveViewport != initialViewport && Items.Any(row => identity(row) == visible)
            && !rows.Any(row => identity(row) == visible)) return null;
        var retained = Trim(rows);
        if (retained is null) return null;
        var tailEvicted = LastIdentity(retained) != LastIdentity(rows);
        return new(retained, tailEvicted ? null : cursor, tailEvicted ? LastIdentity(retained) : origin,
            origin.HasValue || FirstIdentity(retained) != FirstIdentity(rows),
            tailEvicted || cursor is not null, first.CollectionVersion, first.TotalCount, first.Counts);
    }

    private async Task<Projection?> ReadContinuationAsync(bool preceding, CancellationToken token)
    {
        var query = preceding ? new TaskWindowRead(null, BeforeTaskId: identity(Items[0]))
            : new TaskWindowRead(_cursor, _forwardAnchor);
        var page = await ReadValidatedAsync(query, token, CollectionVersion);
        var inclusiveTail = !preceding && _cursor is null && _forwardAnchor == LastIdentity(Items);
        var incoming = inclusiveTail && FirstIdentity(page.Items) == _forwardAnchor
            ? page.Items.Skip(1).ToArray() : page.Items;
        VerifyDistinct(Items, incoming);
        var combined = preceding ? incoming.Concat(Items).ToList() : Items.Concat(incoming).ToList();
        var retained = Trim(combined);
        if (retained is null || preceding && FirstIdentity(retained) != FirstIdentity(combined)) return null;
        var headEvicted = FirstIdentity(retained) != FirstIdentity(combined);
        var tailEvicted = LastIdentity(retained) != LastIdentity(combined);
        return new(retained, tailEvicted ? null : preceding ? _cursor : page.NextCursor,
            tailEvicted ? LastIdentity(retained) : _forwardAnchor,
            preceding ? page.NextCursor is not null : HasEarlierResults || headEvicted,
            preceding ? _hasMore || tailEvicted : page.NextCursor is not null || tailEvicted,
            page.CollectionVersion, page.TotalCount, page.Counts);
    }

    private async Task<PageDto<T>> ReadValidatedAsync(TaskWindowRead query, CancellationToken token, string? version = null)
    {
        token.ThrowIfCancellationRequested();
        if (_owner?.Invoke() != true || _disposed) throw new OperationCanceledException();
        var page = await _read!(query, token);
        token.ThrowIfCancellationRequested();
        var completeLegacy = isCompleteLegacyPage?.Invoke(page) == true && page.NextCursor is null;
        if ((!completeLegacy && page.Items.Count > PageSize) || string.IsNullOrWhiteSpace(page.CollectionVersion) || page.TotalCount < 0
            || page.Counts is { ActiveCount: < 0 } or { ArchivedCount: < 0 }
            || page.Items.Any(row => identity(row) <= 0) || page.Items.Select(identity).Distinct().Count() != page.Items.Count
            || page.NextCursor is not null && (string.IsNullOrWhiteSpace(page.NextCursor) || page.NextCursor.Length > 4096
                || page.Items.Count == 0 || page.NextCursor == query.Cursor)
            || query.BeforeTaskId.HasValue && !page.IsAnchoredWindow)
            throw new InvalidOperationException("The task read did not match the requested window.");
        if (version is not null && page.CollectionVersion != version)
            throw new KanbanApiException(HttpStatusCode.Conflict, "The board changed.", "paging_collection_changed");
        return page;
    }

    private bool CanShift(bool preceding)
    {
        if (Items.Count < MaximumRetainedTasks) return true;
        var bookmark = _bookmark();
        var index = Items.ToList().FindIndex(row => identity(row) == bookmark?.TaskId);
        if (index < 0) return false;
        var evicted = preceding ? Items.TakeLast(PageSize) : Items.Take(PageSize);
        return (preceding ? index < Items.Count - PageSize : index >= PageSize)
            && !evicted.Any(row => bookmark!.PinnedTaskIds.Contains(identity(row)));
    }

    private IReadOnlyList<T>? Trim(IReadOnlyList<T> rows)
    {
        if (rows.Count <= MaximumRetainedTasks) return rows;
        var bookmark = _bookmark();
        var viewport = rows.ToList().FindIndex(row => identity(row) == bookmark?.TaskId);
        var protectedIndices = rows.Select((row, index) => (row, index))
            .Where(pair => bookmark?.PinnedTaskIds.Contains(identity(pair.row)) == true).Select(pair => pair.index).ToList();
        if (viewport >= 0)
        {
            protectedIndices.Add(Math.Max(0, viewport - 8));
            protectedIndices.Add(Math.Min(rows.Count - 1, viewport + PageSize));
        }
        else protectedIndices.Add(0);
        var first = protectedIndices.Min();
        var last = protectedIndices.Max();
        if (last - first >= MaximumRetainedTasks) return null;
        var start = Math.Max(0, Math.Min(Math.Min(first, last - MaximumRetainedTasks + 1), Math.Max(0, viewport - PageSize)));
        return rows.Skip(start).Take(MaximumRetainedTasks).ToArray();
    }

    private void VerifyDistinct(IEnumerable<T> existing, IEnumerable<T> incoming)
    {
        var identities = existing.Select(identity).ToHashSet();
        if (incoming.Any(row => !identities.Add(identity(row)))) throw new InvalidOperationException("The task window contained duplicate rows.");
    }

    private void ReplaceItems(IReadOnlyList<T> rows)
    {
        var live = rows.Select(identity).ToHashSet();
        for (var index = Items.Count - 1; index >= 0; index--)
            if (!live.Contains(identity(Items[index])))
                Items.RemoveAt(index);
        for (var index = 0; index < rows.Count; index++)
        {
            var found = index;
            var rowIdentity = identity(rows[index]);
            while (found < Items.Count && identity(Items[found]) != rowIdentity) found++;
            if (found == Items.Count) Items.Insert(index, rows[index]);
            else
            {
                if (found != index) Items.Move(found, index);
                if (Items[index] != rows[index]) Items[index] = rows[index];
            }
        }
    }

    private bool IsCurrent(long generation, CancellationTokenSource request) => !_disposed && generation == _generation
        && ReferenceEquals(_request, request) && !request.IsCancellationRequested && _owner?.Invoke() == true;

    public void CancelPendingRead(bool notify = true)
    {
        _generation++;
        _request?.Cancel();
        _request = null;
        IsLoading = false;
        if (notify) NotifyState();
    }

    private void NotifyState()
    {
        foreach (var name in new[] { nameof(IsLoading), nameof(HasMore), nameof(CanLoadMore), nameof(CanLoadPrevious),
            nameof(RequiresRefresh), nameof(IsComplete), nameof(CollectionVersion), nameof(TotalCount), nameof(Counts), nameof(Error),
            nameof(ErrorStatusCode), nameof(HasError), nameof(HasStatus), nameof(IsAccessDenied), nameof(IsAnchoredWindow), nameof(HasEarlierResults) })
            OnPropertyChanged(name);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelPendingRead();
        _read = null;
        _owner = null;
        _bookmark = () => null;
        AcceptPublication = null;
        Items.Clear();
    }

    private int? FirstIdentity(IEnumerable<T> rows) => rows.FirstOrDefault() is { } row ? identity(row) : null;
    private int? LastIdentity(IEnumerable<T> rows) => rows.LastOrDefault() is { } row ? identity(row) : null;

    private sealed record Projection(IReadOnlyList<T> Rows, string? Cursor, int? ForwardAnchor,
        bool HasPrevious, bool HasMore, string Version, long? TotalCount, PageCountsDto? Counts);
}
