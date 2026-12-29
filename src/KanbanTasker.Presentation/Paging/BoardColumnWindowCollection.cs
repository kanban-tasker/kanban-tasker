using System.Collections.ObjectModel;
using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Paging;

public sealed record BoardColumnWindowRead(string? Cursor, int? AnchorColumnId = null, int? BeforeColumnId = null);
public sealed record BoardColumnWindowBookmark(int? ColumnId, IReadOnlySet<int> PinnedColumnIds);

/// <summary>Reversible configured headers; task windows and editable details have independent owners.</summary>
public sealed class BoardColumnWindowCollection : Observable, IDisposable
{
    public const int MaximumRetainedColumns = 100;
    public const int PageSize = 50;
    private readonly IncrementalPageCollection<BoardColumnSummaryDto, string> _legacy = new(
        BoardTaskPageCollection.ColumnIdentity, BoardTaskPageCollection.DescribePageError,
        automaticallyRefreshChangedCollection: false, requiresOwnerRecovery: BoardTaskPageCollection.IsInvalidContinuation);
    private readonly ObservableCollection<BoardColumnSummaryDto> _items = [];
    private Func<BoardColumnWindowRead, CancellationToken, Task<PageDto<BoardColumnSummaryDto>>>? _read;
    private Func<bool>? _owner;
    private Func<BoardColumnWindowBookmark?> _bookmark = () => null;
    private CancellationTokenSource? _request;
    private long _generation;
    private bool _bounded;
    private bool _disposed;
    private bool _loaded;
    private bool _more;
    private bool _earlier;
    private bool _loading;
    private bool _refresh;
    private bool _denied;
    private string? _cursor;
    private int? _anchor;
    private int _refreshCount;
    private string? _version;
    private long? _total;
    private long? _matchedTasks;
    private string _error = string.Empty;
    private HttpStatusCode? _status;

    public BoardColumnWindowCollection() => _legacy.PropertyChanged += (_, args) =>
    {
        if (!_bounded) OnPropertyChanged(args.PropertyName);
    };

    public ObservableCollection<BoardColumnSummaryDto> Items => _bounded ? _items : _legacy.Items;
    public bool IsLoading => _bounded ? _loading : _legacy.IsLoading;
    public bool HasMore => _bounded ? !_loaded || _more : _legacy.HasMore;
    public bool RequiresRefresh => _bounded ? _refresh : _legacy.RequiresRefresh;
    public bool IsAccessDenied => _bounded ? _denied : _legacy.IsAccessDenied;
    public bool HasEarlierResults => _bounded ? _earlier : _legacy.HasEarlierResults;
    public bool IsAnchoredWindow => _bounded ? _earlier : _legacy.IsAnchoredWindow;
    public bool IsComplete => _bounded ? _loaded && !_more && !_earlier && !_refresh : _legacy.IsComplete;
    public bool CanLoadMore => _bounded ? Available && HasMore : _legacy.CanLoadMore;
    public bool CanLoadPrevious => _bounded && Available && _earlier && _items.Count > 0;
    public string? CollectionVersion => _bounded ? _version : _legacy.CollectionVersion;
    public long? TotalCount => _bounded ? _total : _legacy.TotalCount;
    public long? MatchedTaskCount => _bounded ? _matchedTasks : null;
    public string Error => _bounded ? _error : _legacy.Error;
    public HttpStatusCode? ErrorStatusCode => _bounded ? _status : _legacy.ErrorStatusCode;
    public bool HasError => Error.Length > 0;
    public bool HasStatus => IsLoading || HasError || HasEarlierResults;
    private bool Available => !_disposed && _read is not null && !_loading && !_refresh;

    public void Reset(Func<string?, CancellationToken, Task<PageDto<BoardColumnSummaryDto>>> read, Func<bool> owner)
    {
        Clear();
        _bounded = false;
        _legacy.Reset(read, owner);
        NotifyState();
    }

    public void ResetBounded(Func<BoardColumnWindowRead, CancellationToken, Task<PageDto<BoardColumnSummaryDto>>> read,
        Func<bool> owner, Func<BoardColumnWindowBookmark?> bookmark, int? anchor = null, int retainedCount = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Clear();
        _bounded = true;
        _read = read;
        _owner = owner;
        _bookmark = bookmark;
        _anchor = anchor;
        _earlier = anchor.HasValue;
        _refreshCount = Math.Clamp(retainedCount, 0, MaximumRetainedColumns);
        NotifyState();
    }

    public Task LoadMoreAsync() => !_bounded ? _legacy.LoadMoreAsync()
        : CanLoadMore && CanShift(false) ? LoadAsync(false, false) : Task.CompletedTask;
    public Task LoadPreviousAsync() => CanLoadPrevious && CanShift(true) ? LoadAsync(true, false) : Task.CompletedTask;
    public Task RefreshAsync()
    {
        if (!_bounded) return _legacy.RefreshAsync();
        CancelPendingRead();
        _refresh = false;
        _refreshCount = _items.Count;
        _anchor = _earlier ? _items.FirstOrDefault()?.Id : null;
        return _read is null ? Task.CompletedTask : LoadAsync(false, true);
    }

    private async Task LoadAsync(bool preceding, bool refresh)
    {
        var generation = _generation;
        var request = new CancellationTokenSource();
        _request = request;
        _loading = true;
        _error = string.Empty;
        _status = null;
        NotifyState();
        try
        {
            var projection = await ReadProjectionAsync(preceding, refresh, request.Token);
            if (!Current(generation, request) || projection is null) return;
            ReplaceItems(projection.Rows);
            _cursor = projection.Cursor;
            _anchor = projection.Anchor;
            _earlier = projection.Earlier;
            _more = projection.More;
            _version = projection.Version;
            _total = projection.Total ?? _total;
            _matchedTasks = projection.MatchedTasks ?? _matchedTasks;
            _loaded = true;
            _refresh = false;
            _denied = false;
        }
        catch (Exception) when (!Current(generation, request)) { }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception) when (exception is KanbanApiException
            { StatusCode: HttpStatusCode.Conflict, Code: "paging_collection_changed" }
            || BoardTaskPageCollection.IsInvalidContinuation(exception))
        {
            _refresh = true;
            _status = (exception as KanbanApiException)?.StatusCode;
            _error = "These results changed. Refresh to see the latest items.";
        }
        catch (KanbanApiException exception) when (exception.StatusCode is HttpStatusCode.Unauthorized
            or HttpStatusCode.PaymentRequired or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            _denied = true;
            _refresh = true;
            _cursor = null;
            _more = _earlier = false;
            _version = null;
            _total = _matchedTasks = null;
            _items.Clear();
            _status = exception.StatusCode;
            _error = BoardTaskPageCollection.DescribePageError(exception);
        }
        catch (Exception exception)
        {
            _status = (exception as KanbanApiException)?.StatusCode;
            _error = BoardTaskPageCollection.DescribePageError(exception);
        }
        finally
        {
            if (ReferenceEquals(_request, request))
            {
                _request = null;
                _loading = false;
                NotifyState();
            }
            request.Dispose();
        }
    }

    private async Task<Projection?> ReadProjectionAsync(bool preceding, bool refresh, CancellationToken token)
    {
        try
        {
            return !_loaded || refresh ? await ReadRefreshAsync(token) : await ReadContinuationAsync(preceding, token);
        }
        catch (KanbanApiException exception) when (exception is
            { StatusCode: HttpStatusCode.NotFound, Code: "paging_resource_not_found" } && (preceding || _anchor.HasValue))
        {
            // A configured seek can disappear while its board remains authorized.
            // One unanchored page establishes authority and a fresh bounded origin;
            // failures leave the old projection untouched, real denial clears it.
            var authority = await ReadValidatedAsync(new(null), token);
            return new(authority.Items, authority.NextCursor, null, false, authority.NextCursor is not null,
                authority.CollectionVersion, authority.TotalCount, authority.BoardColumnCounts?.MatchedTaskCount);
        }
    }

    private async Task<Projection?> ReadRefreshAsync(CancellationToken token)
    {
        var first = await ReadValidatedAsync(new(null, _anchor), token);
        var rows = first.Items.ToList();
        var cursor = first.NextCursor;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (cursor is not null && rows.Count < _refreshCount)
        {
            if (!seen.Add(cursor)) throw new InvalidOperationException("The header continuation did not progress.");
            var page = await ReadValidatedAsync(new(cursor, _anchor), token, first.CollectionVersion);
            VerifyDistinct(rows, page.Items);
            rows.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        var retained = Trim(rows, false);
        if (retained is null) return null;
        var tailEvicted = retained.LastOrDefault()?.Id != rows.LastOrDefault()?.Id;
        return new(retained, tailEvicted ? null : cursor, tailEvicted ? retained.LastOrDefault()?.Id : _anchor,
            _anchor.HasValue || retained.FirstOrDefault()?.Id != rows.FirstOrDefault()?.Id,
            tailEvicted || cursor is not null, first.CollectionVersion, first.TotalCount, first.BoardColumnCounts?.MatchedTaskCount);
    }

    private async Task<Projection?> ReadContinuationAsync(bool preceding, CancellationToken token)
    {
        var query = preceding ? new BoardColumnWindowRead(null, BeforeColumnId: _items[0].Id) : new(_cursor, _anchor);
        var page = await ReadValidatedAsync(query, token, _version);
        var inclusiveTail = !preceding && _cursor is null && _anchor == _items.LastOrDefault()?.Id;
        var incoming = inclusiveTail && page.Items.FirstOrDefault()?.Id == _anchor ? page.Items.Skip(1).ToArray() : page.Items;
        VerifyDistinct(_items, incoming);
        var rows = preceding ? incoming.Concat(_items).ToArray() : _items.Concat(incoming).ToArray();
        var retained = Trim(rows, preceding);
        if (retained is null || preceding && retained.FirstOrDefault()?.Id != rows.FirstOrDefault()?.Id) return null;
        var headEvicted = retained.FirstOrDefault()?.Id != rows.FirstOrDefault()?.Id;
        var tailEvicted = retained.LastOrDefault()?.Id != rows.LastOrDefault()?.Id;
        return new(retained, tailEvicted ? null : preceding ? _cursor : page.NextCursor,
            tailEvicted ? retained.LastOrDefault()?.Id : _anchor,
            preceding ? page.NextCursor is not null : _earlier || headEvicted,
            preceding ? _more || tailEvicted : page.NextCursor is not null || tailEvicted,
            page.CollectionVersion, page.TotalCount, page.BoardColumnCounts?.MatchedTaskCount);
    }

    private async Task<PageDto<BoardColumnSummaryDto>> ReadValidatedAsync(BoardColumnWindowRead query,
        CancellationToken token, string? version = null)
    {
        token.ThrowIfCancellationRequested();
        if (_owner?.Invoke() != true || _disposed) throw new OperationCanceledException();
        var page = await _read!(query, token);
        token.ThrowIfCancellationRequested();
        if (page.Items.Count > PageSize || string.IsNullOrWhiteSpace(page.CollectionVersion) || page.TotalCount < 0
            || page.BoardColumnCounts?.MatchedTaskCount < 0 || page.Items.Any(row => row.Id <= 0 || row.TaskCount < 0)
            || page.Items.Select(row => row.Id).Distinct().Count() != page.Items.Count
            || page.NextCursor is not null && (string.IsNullOrWhiteSpace(page.NextCursor) || page.NextCursor.Length > 4096
                || page.Items.Count == 0 || page.NextCursor == query.Cursor)
            || (query.AnchorColumnId.HasValue || query.BeforeColumnId.HasValue) && !page.IsAnchoredWindow)
            throw new InvalidOperationException("The header read did not match the requested window.");
        if (version is not null && page.CollectionVersion != version)
            throw new KanbanApiException(HttpStatusCode.Conflict, "The board changed.", "paging_collection_changed");
        return page;
    }

    private bool CanShift(bool preceding)
    {
        if (_items.Count < MaximumRetainedColumns) return true;
        var bookmark = _bookmark();
        var index = _items.ToList().FindIndex(row => row.Id == bookmark?.ColumnId);
        if (index < 0) return false;
        var evicted = preceding ? _items.TakeLast(PageSize) : _items.Take(PageSize);
        return (preceding ? index < _items.Count - PageSize : index >= PageSize)
            && !evicted.Any(row => bookmark!.PinnedColumnIds.Contains(row.Id));
    }

    private IReadOnlyList<BoardColumnSummaryDto>? Trim(IReadOnlyList<BoardColumnSummaryDto> rows, bool preceding)
    {
        if (rows.Count <= MaximumRetainedColumns) return rows;
        var bookmark = _bookmark();
        var viewport = rows.ToList().FindIndex(row => row.Id == bookmark?.ColumnId);
        if (viewport < 0) return null;
        var protectedIndices = rows.Select((row, index) => (row, index))
            .Where(pair => bookmark?.PinnedColumnIds.Contains(pair.row.Id) == true).Select(pair => pair.index).ToList();
        protectedIndices.Add(Math.Max(0, viewport - 2));
        protectedIndices.Add(Math.Min(rows.Count - 1, viewport + 12));
        var minimum = Math.Max(0, protectedIndices.Max() - MaximumRetainedColumns + 1);
        var maximum = Math.Min(protectedIndices.Min(), rows.Count - MaximumRetainedColumns);
        if (minimum > maximum) return null;
        var start = Math.Clamp(preceding ? 0 : rows.Count - MaximumRetainedColumns, minimum, maximum);
        return rows.Skip(start).Take(MaximumRetainedColumns).ToArray();
    }

    private static void VerifyDistinct(IEnumerable<BoardColumnSummaryDto> existing, IEnumerable<BoardColumnSummaryDto> incoming)
    {
        var ids = existing.Select(row => row.Id).ToHashSet();
        if (incoming.Any(row => !ids.Add(row.Id))) throw new InvalidOperationException("The header window contained duplicate IDs.");
    }

    private void ReplaceItems(IReadOnlyList<BoardColumnSummaryDto> rows)
    {
        var ids = rows.Select(row => row.Id).ToHashSet();
        for (var index = _items.Count - 1; index >= 0; index--) if (!ids.Contains(_items[index].Id)) _items.RemoveAt(index);
        for (var index = 0; index < rows.Count; index++)
        {
            var found = _items.ToList().FindIndex(index, row => row.Id == rows[index].Id);
            if (found < 0) _items.Insert(index, rows[index]);
            else
            {
                if (found != index) _items.Move(found, index);
                if (_items[index] != rows[index]) _items[index] = rows[index];
            }
        }
    }

    private bool Current(long generation, CancellationTokenSource request) => !_disposed && generation == _generation
        && ReferenceEquals(_request, request) && !request.IsCancellationRequested && _owner?.Invoke() == true;
    public void CancelPendingRead()
    {
        _generation++;
        _request?.Cancel();
        _request = null;
        _loading = false;
        _legacy.CancelPendingRead();
        NotifyState();
    }
    public void Clear()
    {
        CancelPendingRead();
        _legacy.Clear();
        _read = null;
        _owner = null;
        _loaded = _more = _earlier = _refresh = _denied = false;
        _cursor = _version = null;
        _anchor = null;
        _total = _matchedTasks = null;
        _status = null;
        _error = string.Empty;
        _items.Clear();
        NotifyState();
    }
    private void NotifyState()
    {
        foreach (var property in new[] { nameof(Items), nameof(IsLoading), nameof(HasMore), nameof(CanLoadMore),
            nameof(CanLoadPrevious), nameof(RequiresRefresh), nameof(IsComplete), nameof(CollectionVersion), nameof(TotalCount),
            nameof(MatchedTaskCount), nameof(Error), nameof(ErrorStatusCode), nameof(HasError), nameof(HasStatus),
            nameof(IsAccessDenied), nameof(IsAnchoredWindow), nameof(HasEarlierResults) }) OnPropertyChanged(property);
    }
    public void Dispose()
    {
        if (_disposed) return;
        Clear();
        _disposed = true;
        _legacy.Dispose();
    }
    private sealed record Projection(IReadOnlyList<BoardColumnSummaryDto> Rows, string? Cursor, int? Anchor,
        bool Earlier, bool More, string Version, long? Total, long? MatchedTasks);
}
