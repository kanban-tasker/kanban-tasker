using System.Collections.ObjectModel;
using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Presentation.Paging;

/// <summary>A calendar projection window. Ordinals are opaque identities, not display order.</summary>
public sealed class SchedulePageCollection : Observable, IDisposable
{
    public const int MaximumRetainedRows = 300;
    public const int PageSize = 50;
    private readonly bool _retainCompleteRange;
    private readonly HashSet<string> _continuationCursors = new(StringComparer.Ordinal);

    private Func<PageRequest, Guid?, ScheduleOccurrenceSeekQuery?, CancellationToken, Task<SchedulePageReadResult>>? _read;
    private Func<bool>? _isOwnerCurrent;
    private CancellationTokenSource? _request;
    private CancellationTokenSource? _cooldown;
    private Guid? _projectionId;
    private string? _version;
    private string? _cursor;
    private ScheduleOccurrenceSeekQuery? _cursorSeek;
    private long? _beginningOrdinal;
    private long? _totalCount;
    private DateTimeOffset _retryAfter;
    private DateTimeOffset _preparationExpiresAt;
    private long _generation;
    private bool _hasLoaded;
    private bool _hasMore;
    private bool _hasEarlier;
    private bool _requiresRefresh;
    private bool _accessDenied;
    private bool _disposed;
    private bool _recoveredProjection;
    private Direction? _retryDirection;
    private string _preparationMessage = string.Empty;
    private string _error = string.Empty;

    public SchedulePageCollection(bool retainCompleteRange = false) => _retainCompleteRange = retainCompleteRange;

    public ObservableCollection<ScheduleOccurrenceDto> Items { get; } = [];
    public bool IsLoading => _request is not null;
    public bool IsCoolingDown => DateTimeOffset.UtcNow < _retryAfter;
    public bool HasError => _error.Length != 0;
    public string Error => _error;
    public bool IsAccessDenied => _accessDenied;
    public bool RequiresRefresh => _requiresRefresh;
    public long? TotalCount => _totalCount;
    public bool HasEarlier => _hasEarlier;
    public bool IsComplete => _hasLoaded && !_hasMore && !_hasEarlier && !_requiresRefresh && !_accessDenied
        && _retryDirection is null;
    public bool CanLoadMore => CanRead && !_requiresRefresh && (!_hasLoaded || _hasMore || _retryDirection is not null);
    public bool CanLoadEarlier => CanRead && !_requiresRefresh && _hasEarlier && _retryDirection is null;
    public bool CanLoadBeginning => CanRead && (_hasEarlier || _requiresRefresh);
    public string PreparationMessage => _preparationMessage;
    public bool HasStatus => !IsComplete || IsLoading || HasError;
    public string ContinuationLabel => HasError ? "Retry calendar loading" : "Load later entries";
    public string BeginningLabel => _requiresRefresh ? "Reload calendar" : "Beginning";
    public string Completeness => _totalCount is long count
        ? IsComplete ? string.Empty : $"{Items.Count:N0} of {count:N0} calendar entries loaded"
        : "Calendar loading is not complete";

    private bool CanRead => !_disposed && _read is not null && !IsLoading && !IsCoolingDown && !_accessDenied;

    public void Reset(
        Func<PageRequest, Guid?, ScheduleOccurrenceSeekQuery?, CancellationToken, Task<SchedulePageReadResult>> read,
        Func<bool> isOwnerCurrent)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Clear();
        _read = read;
        _isOwnerCurrent = isOwnerCurrent;
        NotifyState();
    }

    public Task LoadMoreAsync() => CanLoadMore ? LoadAsync(_retryDirection ?? Direction.Later) : Task.CompletedTask;
    public Task LoadEarlierAsync() => CanLoadEarlier ? LoadAsync(Direction.Earlier) : Task.CompletedTask;
    public Task LoadBeginningAsync() => CanLoadBeginning ? LoadAsync(Direction.Beginning) : Task.CompletedTask;

    public async Task WaitForPreparationAsync(CancellationToken cancellationToken)
    {
        while (IsCoolingDown)
        {
            var now = DateTimeOffset.UtcNow;
            if (_preparationExpiresAt <= now)
            {
                throw ExpirePreparation();
            }

            var remaining = (_retryAfter < _preparationExpiresAt ? _retryAfter : _preparationExpiresAt) - now;
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            await Task.Delay(remaining > TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : remaining, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (_preparationExpiresAt <= DateTimeOffset.UtcNow)
        {
            throw ExpirePreparation();
        }
    }

    private InvalidOperationException ExpirePreparation()
    {
        _preparationMessage = string.Empty;
        _requiresRefresh = true;
        _retryAfter = default;
        _cooldown?.Cancel();
        _error = "Calendar preparation expired. Refresh this date range to try again.";
        NotifyState();
        return new InvalidOperationException(_error);
    }

    private async Task LoadAsync(Direction direction)
    {
        var generation = _generation;
        var request = new CancellationTokenSource();
        _request = request;
        _preparationMessage = string.Empty;
        _error = string.Empty;
        _retryDirection = direction;
        if (direction == Direction.Beginning && _requiresRefresh) _projectionId = null;
        NotifyState();
        try
        {
            if (!IsCurrent(generation, request)) return;
            var (result, readDirection, pageRequest, seek) = await ReadWithOneRefreshAsync(direction, generation, request);
            request.Token.ThrowIfCancellationRequested();
            if (!IsCurrent(generation, request)) return;
            if (result.Page is { } page) Publish(page, readDirection, pageRequest, seek);
            else Prepare(result);
        }
        catch (Exception) when (!IsCurrent(generation, request)) { }
        catch (HttpRequestException exception) when (exception.StatusCode is HttpStatusCode.Unauthorized
            or HttpStatusCode.Forbidden or HttpStatusCode.PaymentRequired or HttpStatusCode.NotFound)
        {
            _accessDenied = true;
            _cursor = null;
            _cursorSeek = null;
            _totalCount = null;
            Items.Clear();
            _error = "This calendar is no longer accessible.";
        }
        catch (KanbanApiException exception) when (exception.Code == "paging_collection_changed")
        {
            _requiresRefresh = true;
            _error = "This calendar changed. Reload this date range to see the latest entries.";
        }
        catch (Exception exception)
        {
            if (exception is KanbanApiException { StatusCode: HttpStatusCode.TooManyRequests } throttled)
                SetCooldown(throttled.RetryAfter ?? TimeSpan.FromSeconds(2));
            if (exception is InvalidDataException) _requiresRefresh = true;
            _error = "The calendar could not finish loading. Retry or refresh this date range.";
        }
        finally
        {
            if (ReferenceEquals(_request, request))
            {
                _request = null;
                NotifyState();
            }
            request.Dispose();
        }
    }

    private async Task<(SchedulePageReadResult Result, Direction Direction, PageRequest Page, ScheduleOccurrenceSeekQuery? Seek)>
        ReadWithOneRefreshAsync(Direction direction, long generation, CancellationTokenSource request)
    {
        var (page, seek) = CreateRequest(direction);
        try
        {
            return (await _read!(page, _projectionId, seek, request.Token), direction, page, seek);
        }
        catch (KanbanApiException exception) when (exception.StatusCode == HttpStatusCode.Conflict
            && exception.Code == "paging_collection_changed")
        {
            if (!IsCurrent(generation, request)) throw new OperationCanceledException();
            if (_retainCompleteRange && _recoveredProjection) throw;
            _recoveredProjection = true;
            // An old ordinal is never forwarded into a replacement projection. Recovery is one bounded first read.
            _projectionId = null;
            _retryDirection = Direction.Beginning;
            var first = new PageRequest { PageSize = PageSize };
            return (await _read!(first, null, null, request.Token), Direction.Beginning, first, null);
        }
    }

    private (PageRequest Page, ScheduleOccurrenceSeekQuery? Seek) CreateRequest(Direction direction)
    {
        var page = new PageRequest { PageSize = PageSize };
        if (direction == Direction.Beginning || Items.Count == 0) return (page, null);
        if (direction == Direction.Earlier)
            return (page, new() { BeforeOccurrenceOrdinal = Items[0].ProjectionOrdinal, CollectionVersion = _version });
        page.Cursor = _cursor;
        return _cursor is not null ? (page, _cursorSeek)
            : (page, new() { AnchorOccurrenceOrdinal = Items[^1].ProjectionOrdinal, CollectionVersion = _version });
    }

    private void Prepare(SchedulePageReadResult result)
    {
        var preparation = result.Preparation ?? throw new InvalidDataException("Calendar preparation is missing.");
        if (preparation.ProjectionId == Guid.Empty ||
            (_projectionId is not null && preparation.ProjectionId != _projectionId))
            throw new InvalidDataException("Calendar preparation changed projection identity.");
        _projectionId = preparation.ProjectionId;
        if (preparation.Status == "failed")
        {
            _requiresRefresh = true;
            throw new InvalidOperationException("Calendar preparation failed.");
        }
        if (preparation.Status is not ("queued" or "processing"))
            throw new InvalidDataException("Calendar preparation status is invalid.");
        _preparationMessage = "Preparing calendar…";
        _preparationExpiresAt = preparation.ExpiresAt;
        _requiresRefresh = false;
        var retryDelay = result.RetryAfter ?? TimeSpan.FromSeconds(2);
        SetCooldown(_retainCompleteRange && retryDelay <= TimeSpan.Zero ? TimeSpan.FromSeconds(2) : retryDelay);
    }

    private void Publish(PageDto<ScheduleOccurrenceDto> page, Direction direction,
        PageRequest request, ScheduleOccurrenceSeekQuery? seek)
    {
        ValidatePage(page, direction, request, seek);
        if (direction == Direction.Beginning || !_hasLoaded)
        {
            Items.Clear();
            _beginningOrdinal = page.Items.Count == 0 ? null : page.Items[0].ProjectionOrdinal;
            _totalCount = page.TotalCount;
            _hasEarlier = false;
            _continuationCursors.Clear();
        }
        var retained = Items.Select(item => item.ProjectionOrdinal).ToHashSet();
        var incoming = page.Items.Where(item => !retained.Contains(item.ProjectionOrdinal)).ToArray();
        if (direction == Direction.Earlier) Prepend(incoming);
        else Append(incoming, page.NextCursor, seek);
        _projectionId = page.ProjectionId;
        _version = page.CollectionVersion;
        _totalCount = page.TotalCount ?? _totalCount;
        _hasEarlier = Items.Count != 0 && Items[0].ProjectionOrdinal != _beginningOrdinal;
        _hasLoaded = true;
        _requiresRefresh = false;
        _retryDirection = null;
        if (page.NextCursor is { } cursor) _continuationCursors.Add(cursor);
    }

    private void ValidatePage(PageDto<ScheduleOccurrenceDto> page, Direction direction,
        PageRequest request, ScheduleOccurrenceSeekQuery? seek)
    {
        if (page.ProjectionId is null || page.ProjectionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(page.CollectionVersion) || page.Items.Count > PageSize || page.TotalCount < 0)
            throw new InvalidDataException("Calendar window metadata is invalid.");
        if (_hasLoaded && direction != Direction.Beginning &&
            (page.ProjectionId != _projectionId || page.CollectionVersion != _version))
            throw new KanbanApiException(HttpStatusCode.Conflict, "The calendar projection changed.", "paging_collection_changed");
        if (_projectionId is not null && !_requiresRefresh && page.ProjectionId != _projectionId)
            throw new InvalidDataException("Calendar preparation and results disagree.");
        ValidateRows(page.Items);
        ValidateContinuation(page, request, seek);
        ValidateWindowConsistency(page, direction, request, seek);
        ValidateCompleteRange(page, direction);
    }

    private void ValidateCompleteRange(PageDto<ScheduleOccurrenceDto> page, Direction direction)
    {
        if (!_retainCompleteRange)
        {
            return;
        }

        if (direction != Direction.Beginning && page.NextCursor is { } cursor
            && _continuationCursors.Contains(cursor))
        {
            throw new InvalidDataException("Calendar continuation repeated an earlier cursor.");
        }

        var totalCount = direction == Direction.Beginning || !_hasLoaded ? page.TotalCount : page.TotalCount ?? _totalCount;
        if (totalCount is null)
        {
            throw new InvalidDataException("The complete calendar count is missing.");
        }

        if (page.NextCursor is null && totalCount is long count
            && (direction == Direction.Beginning || !_hasLoaded ? page.Items.Count : Items.Count + page.Items.Count) != count)
        {
            throw new InvalidDataException("The complete calendar count is inconsistent.");
        }
    }

    private void ValidateWindowConsistency(PageDto<ScheduleOccurrenceDto> page, Direction direction,
        PageRequest request, ScheduleOccurrenceSeekQuery? seek)
    {
        if (direction != Direction.Beginning && _hasLoaded && page.TotalCount is long count
            && _totalCount is long previousCount && count != previousCount)
            throw new InvalidDataException("Calendar count changed inside a fixed projection.");
        if (page.TotalCount is long total && total < page.Items.Count)
            throw new InvalidDataException("Calendar count is smaller than its window.");
        if (page.Items.Count == 0 && (direction == Direction.Earlier || page.TotalCount > 0))
            throw new InvalidDataException("Calendar window did not advance.");
        if (direction == Direction.Beginning || !_hasLoaded) return;
        ValidateRetainedIdentities(page.Items, request.Cursor is null ? seek?.AnchorOccurrenceOrdinal : null);
        if (seek?.AnchorOccurrenceOrdinal is not null && page.Items.Count == 1 && page.NextCursor is not null)
            throw new InvalidDataException("Calendar anchor continuation did not advance.");
    }

    private void ValidateRetainedIdentities(IReadOnlyList<ScheduleOccurrenceDto> rows, long? allowedAnchor)
    {
        var retained = Items.ToDictionary(item => item.ProjectionOrdinal);
        foreach (var row in rows)
        {
            if (retained.TryGetValue(row.ProjectionOrdinal, out var existing))
            {
                if (allowedAnchor != row.ProjectionOrdinal || existing.Id != row.Id)
                    throw new InvalidDataException("Calendar window repeated an occurrence identity.");
            }
        }
    }

    private static void ValidateRows(IReadOnlyList<ScheduleOccurrenceDto> rows)
    {
        var ordinals = new HashSet<long>();
        foreach (var row in rows)
        {
            if (row.ProjectionOrdinal <= 0 || string.IsNullOrWhiteSpace(row.Id) || !ordinals.Add(row.ProjectionOrdinal))
                throw new InvalidDataException("Calendar occurrence identities are invalid.");
        }
    }

    private static void ValidateContinuation(PageDto<ScheduleOccurrenceDto> page, PageRequest request,
        ScheduleOccurrenceSeekQuery? seek)
    {
        if (page.NextCursor is not null && (string.IsNullOrWhiteSpace(page.NextCursor) ||
            page.NextCursor == request.Cursor || page.Items.Count == 0))
            throw new InvalidDataException("Calendar continuation did not advance.");
        if (request.Cursor is null && seek?.AnchorOccurrenceOrdinal is long anchor &&
            (page.Items.Count == 0 || page.Items[0].ProjectionOrdinal != anchor))
            throw new InvalidDataException("Calendar forward seek lost its anchor.");
        if (seek?.BeforeOccurrenceOrdinal is long before && page.Items.Any(item => item.ProjectionOrdinal == before))
            throw new InvalidDataException("Calendar backward seek included its boundary.");
        if (page.IsAnchoredWindow != (seek?.AnchorOccurrenceOrdinal is not null || seek?.BeforeOccurrenceOrdinal is not null))
            throw new InvalidDataException("Calendar results do not match the requested seek.");
    }

    private void Prepend(IReadOnlyList<ScheduleOccurrenceDto> incoming)
    {
        for (var index = incoming.Count - 1; index >= 0; index--) Items.Insert(0, incoming[index]);
        if (_retainCompleteRange || Items.Count <= MaximumRetainedRows) return;
        while (Items.Count > MaximumRetainedRows) Items.RemoveAt(Items.Count - 1);
        _cursor = null;
        _cursorSeek = null;
        _hasMore = true;
    }

    private void Append(IReadOnlyList<ScheduleOccurrenceDto> incoming, string? cursor, ScheduleOccurrenceSeekQuery? seek)
    {
        foreach (var item in incoming) Items.Add(item);
        while (!_retainCompleteRange && Items.Count > MaximumRetainedRows) Items.RemoveAt(0);
        _cursor = cursor;
        // The cursor is bound to its issuing seek, even after that boundary leaves the visible window.
        _cursorSeek = cursor is null || seek is null ? null : new()
        {
            AnchorOccurrenceOrdinal = seek.AnchorOccurrenceOrdinal,
            BeforeOccurrenceOrdinal = seek.BeforeOccurrenceOrdinal,
            CollectionVersion = seek.CollectionVersion
        };
        _hasMore = cursor is not null;
    }

    private bool IsCurrent(long generation, CancellationTokenSource request) => !_disposed &&
        generation == _generation && ReferenceEquals(_request, request) &&
        !request.IsCancellationRequested && (_isOwnerCurrent?.Invoke() ?? false);

    private void SetCooldown(TimeSpan delay)
    {
        var now = DateTimeOffset.UtcNow;
        var boundedDelay = delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
        _retryAfter = boundedDelay > DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + boundedDelay;
        _cooldown?.Cancel();
        _cooldown?.Dispose();
        _cooldown = new CancellationTokenSource();
        _ = NotifyAfterCooldownAsync(_generation, _cooldown.Token);
    }

    private async Task NotifyAfterCooldownAsync(long generation, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                var remaining = _retryAfter - DateTimeOffset.UtcNow;
                if (remaining <= TimeSpan.Zero) break;
                await Task.Delay(remaining > TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : remaining, cancellationToken);
            }
            if (generation == _generation && !cancellationToken.IsCancellationRequested) NotifyState();
        }
        catch (OperationCanceledException) { }
    }

    public void Clear() => ResetState(emptyRange: false);

    public void SetEmptyRange() => ResetState(emptyRange: true);

    private void ResetState(bool emptyRange)
    {
        _generation++;
        _request?.Cancel();
        _request = null;
        _cooldown?.Cancel();
        _cooldown?.Dispose();
        _cooldown = null;
        _read = null;
        _isOwnerCurrent = null;
        _projectionId = null;
        _version = _cursor = null;
        _cursorSeek = null;
        _beginningOrdinal = null;
        _totalCount = emptyRange ? 0 : null;
        _retryAfter = default;
        _preparationExpiresAt = default;
        _continuationCursors.Clear();
        _hasLoaded = emptyRange;
        _hasMore = _hasEarlier = _requiresRefresh = _accessDenied = false;
        _recoveredProjection = false;
        _retryDirection = null;
        _preparationMessage = _error = string.Empty;
        Items.Clear();
        NotifyState();
    }

    private void NotifyState()
    {
        foreach (var name in new[] { nameof(CanLoadMore), nameof(CanLoadEarlier), nameof(CanLoadBeginning),
            nameof(IsLoading), nameof(IsCoolingDown), nameof(IsComplete), nameof(HasEarlier), nameof(HasError),
            nameof(Error), nameof(IsAccessDenied), nameof(RequiresRefresh), nameof(PreparationMessage),
            nameof(Completeness), nameof(HasStatus), nameof(ContinuationLabel), nameof(BeginningLabel), nameof(TotalCount) })
            OnPropertyChanged(name);
    }

    public void Dispose()
    {
        Clear();
        _disposed = true;
    }

    private enum Direction { Later, Earlier, Beginning }
}
