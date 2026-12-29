using System.Collections.ObjectModel;
using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Paging;

public sealed record AiHistoryWindowRead(string? Cursor = null, long? AnchorId = null, long? BeforeId = null);
public sealed record AiHistoryBookmark(long? Id, IReadOnlySet<long> VisibleIds);

/// <summary>The two Kora surfaces share descending Int64 server identities, not editable full graphs.</summary>
public sealed class AiHistoryWindowCollection<T>(Func<T, long> identity, Func<DateTimeOffset>? clock = null) : Observable where T : class
{
    public const int PageSize = 50;
    public const int MaximumRetainedRows = 300;
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private Func<AiHistoryWindowRead, CancellationToken, Task<PageDto<T>>>? _read;
    private Func<CancellationToken, Task>? _confirmAuthority;
    private Func<bool>? _owner;
    private Func<AiHistoryBookmark> _bookmark = () => new(null, new HashSet<long>());
    private CancellationTokenSource? _request;
    private long _generation;
    private string? _cursor;
    private long? _forwardAnchor;
    private bool _loaded;
    private bool _completeLocal;

    public ObservableCollection<T> Items { get; } = [];
    public bool IsLoading { get; private set; }
    public bool HasMore { get; private set; } = true;
    public bool HasEarlierResults { get; private set; }
    public bool CanLoadMore => Available && HasMore && CanShift(false);
    public bool CanLoadPrevious => Available && HasEarlierResults && CanShift(true);
    public bool RequiresRefresh { get; private set; }
    public bool IsAccessDenied { get; private set; }
    public bool IsPlanRestricted { get; private set; }
    public bool IsComplete => _loaded && !HasMore && !HasEarlierResults && !RequiresRefresh;
    public bool HasError => Error.Length > 0;
    public bool NeedsRefresh => RequiresRefresh || HasError;
    public string Error { get; private set; } = string.Empty;
    public string? CollectionVersion { get; private set; }
    public long? TotalCount { get; private set; }
    public DateTimeOffset? RetryAt { get; private set; }
    public event Action? WindowChanging;
    public event Action? WindowChanged;
    private bool Available => _read is not null && !IsLoading && !RequiresRefresh && !IsAccessDenied
        && (RetryAt is null || RetryAt <= _clock());

    public void Reset(Func<AiHistoryWindowRead, CancellationToken, Task<PageDto<T>>> read,
        Func<bool> owner, Func<AiHistoryBookmark> bookmark,
        Func<CancellationToken, Task>? confirmAuthority = null, bool completeLocal = false)
    {
        Clear();
        _read = read;
        _owner = owner;
        _bookmark = bookmark;
        _confirmAuthority = confirmAuthority;
        _completeLocal = completeLocal;
        NotifyState();
    }

    public void CancelPendingRead()
    {
        _generation++;
        _request?.Cancel();
        _request = null;
        IsLoading = false;
        _cursor = null;
        _forwardAnchor = LastId(Items);
    }

    public void Clear()
    {
        CancelPendingRead();
        _read = null;
        _owner = null;
        _confirmAuthority = null;
        _loaded = false;
        _forwardAnchor = null;
        Items.Clear();
        HasMore = true;
        HasEarlierResults = RequiresRefresh = IsAccessDenied = IsPlanRestricted = false;
        CollectionVersion = null;
        TotalCount = null;
        RetryAt = null;
        Error = string.Empty;
        NotifyState();
    }

    public Task LoadMoreAsync() => CanLoadMore ? LoadAsync(Direction.Older) : Task.CompletedTask;
    public Task LoadPreviousAsync() => CanLoadPrevious ? LoadAsync(Direction.Newer) : Task.CompletedTask;

    public void RetireAuthority()
    {
        CancelPendingRead();
        // Preserve the original denial reason when both history windows retire together.
        if (!IsAccessDenied)
        {
            Fail(new KanbanApiException(HttpStatusCode.Forbidden, "Kora history access was lost."));
        }
        NotifyState();
    }

    public void InvalidateAfterWrite()
    {
        CancelPendingRead();
        TotalCount = null;
        RequiresRefresh = true;
        NotifyState();
    }
    public Task RefreshAsync()
    {
        if (_read is null || RetryAt > _clock()) return Task.CompletedTask;
        CancelPendingRead();
        return LoadAsync(Direction.Refresh);
    }

    public void AcknowledgeDeletion(long id)
    {
        CancelPendingRead();
        var row = Items.FirstOrDefault(item => identity(item) == id);
        if (row is null) return;
        WindowChanging?.Invoke();
        Items.Remove(row);
        if (TotalCount is { } count) TotalCount = Math.Max(0, count - 1);
        _forwardAnchor = LastId(Items);
        WindowChanged?.Invoke();
        NotifyState();
    }

    private async Task LoadAsync(Direction direction)
    {
        var generation = _generation;
        var request = new CancellationTokenSource();
        _request = request;
        IsLoading = true;
        Error = string.Empty;
        NotifyState();
        try
        {
            var query = Query(direction);
            Projection projection;
            try { projection = await ReadProjectionAsync(query, direction, request.Token); }
            catch (Exception error) when (Current(generation, request) && Recoverable(error, query))
            {
                projection = await RecoverAsync(error, query, request.Token);
                direction = Direction.Refresh;
            }
            if (!Current(generation, request)) return;
            Publish(projection, direction);
        }
        catch (Exception) when (!Current(generation, request)) { }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) { Fail(error); }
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

    private AiHistoryWindowRead Query(Direction direction) => direction switch
    {
        Direction.Refresh => new(AnchorId: HasEarlierResults ? FirstId(Items) : null),
        Direction.Newer => new(BeforeId: FirstId(Items)),
        _ => new(_cursor, _cursor is null && _loaded ? LastId(Items) : _forwardAnchor)
    };

    private async Task<Projection> ReadProjectionAsync(AiHistoryWindowRead query, Direction direction, CancellationToken token)
    {
        var first = await ReadValidatedAsync(query, token);
        var rows = first.Items.ToList();
        var cursor = first.NextCursor;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var target = direction == Direction.Refresh ? Math.Min(MaximumRetainedRows, Items.Count) : 0;
        while (cursor is not null && rows.Count < target)
        {
            if (seen.Count >= MaximumRetainedRows / PageSize - 1)
                throw new InvalidOperationException("Kora history could not retain this position within its read budget.");
            if (!seen.Add(cursor)) throw new InvalidOperationException("Kora history did not advance.");
            var page = await ReadValidatedAsync(query with { Cursor = cursor }, token);
            RequireVersion(first.CollectionVersion, page.CollectionVersion);
            RequireDistinct(rows, page.Items);
            rows.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        if (direction != Direction.Refresh && _loaded) RequireVersion(CollectionVersion!, first.CollectionVersion);
        if (direction == Direction.Older && _loaded && query.Cursor is null && query.AnchorId.HasValue && query.AnchorId == LastId(Items))
        {
            rows.RemoveAt(0);
            if (rows.Count == 0 && cursor is not null)
                throw new InvalidOperationException("Kora history did not advance beyond its saved position.");
        }
        return new(rows, cursor, first.CollectionVersion, first.TotalCount, query.AnchorId, null);
    }

    private async Task<Projection> RecoverAsync(Exception error, AiHistoryWindowRead query, CancellationToken token)
    {
        var missing = error is KanbanApiException { StatusCode: HttpStatusCode.NotFound };
        var missingId = missing ? query.AnchorId ?? query.BeforeId : null;
        if (missing) await ProveAuthorityAsync(token);
        var anchor = missing ? Neighbor(missingId) : _bookmark().Id ?? FirstId(Items);
        Projection result;
        try { result = await ReadProjectionAsync(new(AnchorId: anchor), Direction.Refresh, token); }
        catch (KanbanApiException failure) when (failure.StatusCode == HttpStatusCode.NotFound)
        {
            await ProveAuthorityAsync(token);
            throw new KanbanApiException(HttpStatusCode.Conflict, "The saved position no longer exists. Refresh to choose another position.", "paging_anchor_missing");
        }
        if (missing) await ProveAuthorityAsync(token);
        return result with { MissingId = missingId };
    }

    private long? Neighbor(long? missing)
    {
        var bookmark = _bookmark();
        if (bookmark.Id is { } visible && visible != missing && Items.Any(row => identity(row) == visible)) return visible;
        var near = Items.FirstOrDefault(row => identity(row) != missing && bookmark.VisibleIds.Contains(identity(row)));
        if (near is not null) return identity(near);
        var index = Items.ToList().FindIndex(row => identity(row) == missing);
        return index >= 0 ? LastId(Items.Take(index)) ?? FirstId(Items.Skip(index + 1)) : FirstId(Items);
    }

    private async Task ProveAuthorityAsync(CancellationToken token)
    {
        try
        {
            EnsureOwner(token);
            if (_confirmAuthority is null) throw new InvalidOperationException();
            await _confirmAuthority(token);
            EnsureOwner(token);
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            EnsureOwner(token);
            throw new KanbanApiException(HttpStatusCode.Forbidden, "Kora history access could not be confirmed.");
        }
    }

    private async Task<PageDto<T>> ReadValidatedAsync(AiHistoryWindowRead query, CancellationToken token)
    {
        EnsureOwner(token);
        var page = await _read!(query, token);
        EnsureOwner(token);
        ValidateShape(page, query);
        return page;
    }

    private void ValidateShape(PageDto<T> page, AiHistoryWindowRead query)
    {
        if (string.IsNullOrWhiteSpace(page.CollectionVersion) || page.TotalCount < 0
            || !_completeLocal && page.Items.Count > PageSize
            || page.Items.Any(row => identity(row) <= 0) || page.Items.Select(identity).Distinct().Count() != page.Items.Count
            || query.Cursor is null && (page.TotalCount is null || page.TotalCount < page.Items.Count))
            throw new InvalidOperationException("Kora history did not match the requested window.");
        ValidateSeek(page, query);
    }

    private void ValidateSeek(PageDto<T> page, AiHistoryWindowRead query)
    {
        ValidateCursor(page, query);
        if ((query.AnchorId.HasValue || query.BeforeId.HasValue) && !page.IsAnchoredWindow
            || query.Cursor is null && query.AnchorId.HasValue && FirstId(page.Items) != query.AnchorId
            || query.BeforeId.HasValue && page.Items.Any(row => identity(row) == query.BeforeId))
            throw new InvalidOperationException("Kora history did not match the requested position.");
    }

    private static void ValidateCursor(PageDto<T> page, AiHistoryWindowRead query)
    {
        if (page.NextCursor is not null && (string.IsNullOrWhiteSpace(page.NextCursor) || page.NextCursor.Length > 4096
            || page.NextCursor == query.Cursor || page.Items.Count == 0))
            throw new InvalidOperationException("Kora history did not advance.");
    }

    private void Publish(Projection projection, Direction direction)
    {
        var incoming = projection.Rows;
        if (direction != Direction.Refresh) RequireDistinct(Items, incoming);
        var combined = direction switch
        {
            Direction.Refresh => incoming,
            Direction.Newer => incoming.Concat(Items).ToArray(),
            _ => Items.Concat(incoming).ToArray()
        };
        var retained = Retain(combined, direction);
        var protectedIds = ProtectedIds();
        if (projection.MissingId is { } missing) protectedIds.Remove(missing);
        if (!protectedIds.Intersect(Items.Select(identity)).All(id => retained.Any(row => identity(row) == id)))
            throw new InvalidOperationException("Your visible position changed. Refresh when ready.");
        var headEvicted = FirstId(retained) != FirstId(combined);
        var tailEvicted = LastId(retained) != LastId(combined);
        WindowChanging?.Invoke();
        ReplaceItems(retained);
        _cursor = tailEvicted ? null : direction == Direction.Newer ? _cursor : projection.Cursor;
        _forwardAnchor = tailEvicted ? LastId(retained) : direction == Direction.Newer ? _forwardAnchor : projection.AnchorId;
        HasEarlierResults = direction == Direction.Newer ? projection.Cursor is not null
            : direction == Direction.Refresh ? projection.AnchorId.HasValue || headEvicted : HasEarlierResults || headEvicted;
        HasMore = direction == Direction.Newer ? HasMore || tailEvicted : projection.Cursor is not null || tailEvicted;
        CollectionVersion = projection.Version;
        TotalCount = projection.TotalCount ?? TotalCount;
        _loaded = true;
        RequiresRefresh = IsAccessDenied = IsPlanRestricted = false;
        RetryAt = null;
        WindowChanged?.Invoke();
    }

    private IReadOnlyList<T> Retain(IReadOnlyList<T> rows, Direction direction) => _completeLocal || rows.Count <= MaximumRetainedRows
        ? rows : direction == Direction.Newer ? rows.Take(MaximumRetainedRows).ToArray() : rows.TakeLast(MaximumRetainedRows).ToArray();

    private bool CanShift(bool newer)
    {
        if (_completeLocal || Items.Count < MaximumRetainedRows) return true;
        var removed = newer ? Items.TakeLast(PageSize) : Items.Take(PageSize - 1);
        var protectedIds = ProtectedIds();
        return !removed.Any(row => protectedIds.Contains(identity(row)));
    }

    private HashSet<long> ProtectedIds()
    {
        var bookmark = _bookmark();
        var ids = bookmark.VisibleIds.ToHashSet();
        if (bookmark.Id is { } id) ids.Add(id);
        return ids;
    }

    private void ReplaceItems(IReadOnlyList<T> rows)
    {
        var live = rows.Select(identity).ToHashSet();
        for (var index = Items.Count - 1; index >= 0; index--)
            if (!live.Contains(identity(Items[index]))) Items.RemoveAt(index);
        for (var index = 0; index < rows.Count; index++)
        {
            var found = index;
            var desired = identity(rows[index]);
            while (found < Items.Count && identity(Items[found]) != desired) found++;
            if (found == Items.Count) Items.Insert(index, rows[index]);
            else
            {
                if (found != index) Items.Move(found, index);
                if (!ReferenceEquals(Items[index], rows[index])) Items[index] = rows[index];
            }
        }
    }

    private void Fail(Exception error)
    {
        IsPlanRestricted = error is KanbanApiException { StatusCode: HttpStatusCode.PaymentRequired };
        if (error is KanbanApiException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            or HttpStatusCode.PaymentRequired or HttpStatusCode.NotFound })
        {
            IsAccessDenied = RequiresRefresh = true;
            Items.Clear();
            CollectionVersion = null;
            TotalCount = null;
            HasMore = HasEarlierResults = false;
        }
        if (error is KanbanApiException { StatusCode: HttpStatusCode.Conflict }) RequiresRefresh = true;
        if (error is KanbanApiException { StatusCode: HttpStatusCode.TooManyRequests } throttled)
            RetryAt = _clock().Add(throttled.RetryAfter ?? TimeSpan.FromSeconds(60));
        Error = IsPlanRestricted ? string.Empty : "Kora history could not be loaded. Refresh when ready.";
    }

    private static bool Recoverable(Exception error, AiHistoryWindowRead query) => error is KanbanApiException api
        && (api.StatusCode == HttpStatusCode.Conflict && api.Code == "paging_collection_changed"
            || api.StatusCode == HttpStatusCode.BadRequest && api.Code == "paging_cursor_invalid" && query.Cursor is not null
            || api.StatusCode == HttpStatusCode.NotFound && api.Code == "paging_resource_not_found"
                && (query.AnchorId.HasValue || query.BeforeId.HasValue));
    private static void RequireVersion(string expected, string actual)
    {
        if (expected != actual) throw new KanbanApiException(HttpStatusCode.Conflict, "Kora history changed.", "paging_collection_changed");
    }
    private void RequireDistinct(IEnumerable<T> existing, IEnumerable<T> incoming)
    {
        var ids = existing.Select(identity).ToHashSet();
        if (incoming.Any(row => !ids.Add(identity(row)))) throw new InvalidOperationException("Kora history contained duplicate rows.");
    }
    private void EnsureOwner(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_owner?.Invoke() != true) throw new OperationCanceledException();
    }
    private bool Current(long generation, CancellationTokenSource request) => generation == _generation
        && ReferenceEquals(_request, request) && !request.IsCancellationRequested && _owner?.Invoke() == true;
    private long? FirstId(IEnumerable<T> rows) => rows.FirstOrDefault() is { } row ? identity(row) : null;
    private long? LastId(IEnumerable<T> rows) => rows.LastOrDefault() is { } row ? identity(row) : null;
    private void NotifyState()
    {
        foreach (var name in new[] { nameof(IsLoading), nameof(HasMore), nameof(CanLoadMore), nameof(CanLoadPrevious),
            nameof(HasEarlierResults), nameof(RequiresRefresh), nameof(IsAccessDenied), nameof(IsPlanRestricted), nameof(IsComplete), nameof(HasError),
            nameof(NeedsRefresh),
            nameof(Error), nameof(CollectionVersion), nameof(TotalCount), nameof(RetryAt) }) OnPropertyChanged(name);
    }
    private enum Direction { Refresh, Older, Newer }
    private sealed record Projection(IReadOnlyList<T> Rows, string? Cursor, string Version, long? TotalCount,
        long? AnchorId, long? MissingId);
}
