using System.Collections.ObjectModel;
using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Paging;

public sealed record AiContextPageRead(string? Cursor = null, int? AnchorId = null, int? BeforeId = null);

/// <summary>One board-context page; real server seeks preserve reachability without cursor history.</summary>
public sealed class AiContextPageCollection : Observable
{
    public const int PageSize = 50;
    private Func<AiContextPageRead, CancellationToken, Task<PageDto<BoardSummaryDto>>>? _read;
    private Func<bool>? _owner;
    private CancellationTokenSource? _request;
    private CancellationTokenSource? _cooldown;
    private long _generation;
    private AiContextPageRead? _next;
    private AiContextPageRead _retry = new();
    private bool _loaded;

    public ObservableCollection<BoardSummaryDto> Items { get; } = [];
    public bool IsLoading { get; private set; }
    public bool HasError => Error.Length > 0;
    public string Error { get; private set; } = string.Empty;
    public bool IsAccessDenied { get; private set; }
    public bool HasPrevious { get; private set; }
    public long? TotalCount { get; private set; }
    public string? CollectionVersion { get; private set; }
    public DateTimeOffset? RetryAt { get; private set; }
    public bool CanRead => _read is not null && !IsLoading && (RetryAt is null || RetryAt <= DateTimeOffset.UtcNow);
    public bool CanLoadMore => CanRead && (HasError || !_loaded || _next is not null);
    public bool CanLoadPrevious => CanRead && HasPrevious && Items.Count > 0;

    public void Reset(Func<AiContextPageRead, CancellationToken, Task<PageDto<BoardSummaryDto>>> read, Func<bool> owner)
    {
        Clear();
        _read = read;
        _owner = owner;
        NotifyState();
    }

    public void CancelPendingRead()
    {
        _generation++;
        _cooldown?.Cancel();
        _cooldown = null;
        _request?.Cancel();
        _request = null;
        IsLoading = false;
        NotifyState();
    }

    public void Clear()
    {
        CancelPendingRead();
        _read = null;
        _owner = null;
        _next = null;
        _retry = new();
        _loaded = HasPrevious = IsAccessDenied = false;
        CollectionVersion = null;
        TotalCount = null;
        RetryAt = null;
        Error = string.Empty;
        Items.Clear();
        NotifyState();
    }

    public Task BeginningAsync() => CanRead ? ReadAsync(new()) : Task.CompletedTask;
    public Task LoadMoreAsync() => CanLoadMore ? ReadAsync(HasError ? _retry : _next ?? new()) : Task.CompletedTask;
    public Task LoadPreviousAsync() => CanLoadPrevious ? ReadAsync(new(BeforeId: Items[0].Id)) : Task.CompletedTask;

    private async Task ReadAsync(AiContextPageRead seek)
    {
        var generation = _generation;
        var read = _read!;
        var request = new CancellationTokenSource();
        _request = request;
        _retry = seek;
        IsLoading = true;
        Error = string.Empty;
        NotifyState();
        bool Current() => generation == _generation && ReferenceEquals(_request, request)
            && !request.IsCancellationRequested && _owner?.Invoke() == true;
        try
        {
            PageDto<BoardSummaryDto> page;
            try
            {
                page = await read(seek, request.Token);
                if (!Current()) return;
                Validate(page, seek);
            }
            catch (KanbanApiException exception) when (Current() && Recoverable(exception, seek))
            {
                seek = new();
                _retry = seek;
                page = await read(seek, request.Token);
            }
            if (!Current()) return;
            Validate(page, seek);
            HasPrevious = seek.BeforeId.HasValue ? page.NextCursor is not null : seek.Cursor is not null || seek.AnchorId.HasValue;
            _next = seek.BeforeId.HasValue
                ? page.Items.Count > 0 ? new(AnchorId: page.Items[^1].Id) : null
                : page.NextCursor is null ? null : new(page.NextCursor, seek.AnchorId);
            Items.Clear();
            foreach (var board in page.Items)
            {
                Items.Add(board);
            }
            TotalCount = page.TotalCount ?? TotalCount;
            CollectionVersion = page.CollectionVersion;
            _loaded = true;
            IsAccessDenied = false;
            RetryAt = null;
        }
        catch (Exception) when (!Current()) { }
        catch (KanbanApiException exception) { Fail(exception); }
        catch (Exception) { Error = "Board context could not load. Retry or return to the beginning."; }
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

    private void Validate(PageDto<BoardSummaryDto> page, AiContextPageRead seek)
    {
        if (!ValidMetadata(page, seek))
            throw new InvalidDataException("The board-context page did not match the requested contract.");
        if (seek.Cursor is not null && page.CollectionVersion != CollectionVersion)
            throw new KanbanApiException(HttpStatusCode.Conflict, "Board context changed.", "paging_collection_changed");
        if (!ValidRows(page, seek) || !ValidCursor(page, seek))
            throw new InvalidDataException("The board-context page did not match the requested contract.");
    }

    private static bool ValidMetadata(PageDto<BoardSummaryDto> page, AiContextPageRead seek) =>
        page.Items.Count <= PageSize && !string.IsNullOrWhiteSpace(page.CollectionVersion)
        && page.TotalCount is not < 0 && (page.TotalCount is null || page.TotalCount >= page.Items.Count)
        && (seek.Cursor is not null || page.TotalCount is not null)
        && page.IsAnchoredWindow == (seek.AnchorId.HasValue || seek.BeforeId.HasValue);

    private bool ValidRows(PageDto<BoardSummaryDto> page, AiContextPageRead seek)
    {
        if (page.Items.Any(board => board.Id <= 0) || page.Items.Select(board => board.Id).Distinct().Count() != page.Items.Count)
            return false;
        if (seek.Cursor is not null && page.Items.Any(board => Items.Any(retained => retained.Id == board.Id)))
            return false;
        if (seek.BeforeId.HasValue && page.Items.Any(board => board.Id == seek.BeforeId)) return false;
        return seek.AnchorId is null || seek.Cursor is not null || page.Items.Count > 0 && page.Items[0].Id == seek.AnchorId;
    }

    private static bool ValidCursor(PageDto<BoardSummaryDto> page, AiContextPageRead seek) =>
        page.NextCursor is null || !string.IsNullOrWhiteSpace(page.NextCursor) && page.NextCursor.Length <= 4096
            && page.NextCursor != seek.Cursor && page.Items.Count > 0;

    private static bool Recoverable(KanbanApiException exception, AiContextPageRead seek) =>
        exception.StatusCode == HttpStatusCode.Conflict && exception.Code == "paging_collection_changed"
        || seek.Cursor is not null && exception.StatusCode == HttpStatusCode.BadRequest && exception.Code == "paging_cursor_invalid";

    private void Fail(KanbanApiException exception)
    {
        if (exception.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            or HttpStatusCode.PaymentRequired or HttpStatusCode.NotFound)
        {
            Items.Clear();
            _next = null;
            TotalCount = null;
            HasPrevious = false;
            IsAccessDenied = true;
        }
        if (exception.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var delay = exception.RetryAfter ?? TimeSpan.FromSeconds(60);
            var now = DateTimeOffset.UtcNow;
            var positive = delay > TimeSpan.Zero ? delay : TimeSpan.FromSeconds(1);
            RetryAt = now.Add(positive < DateTimeOffset.MaxValue - now ? positive : DateTimeOffset.MaxValue - now);
            _cooldown?.Cancel();
            var cooldown = new CancellationTokenSource();
            _cooldown = cooldown;
            _ = UiTask.ObserveAsync(NotifyAfterCooldownAsync(cooldown, _generation));
            Error = "Too many requests. Wait for the cooldown, then retry board context.";
        }
        else Error = "Board context could not load. Retry or return to the beginning.";
    }

    private async Task NotifyAfterCooldownAsync(CancellationTokenSource cooldown, long generation)
    {
        try
        {
            while (RetryAt is { } retryAt && retryAt > DateTimeOffset.UtcNow)
            {
                var remaining = retryAt - DateTimeOffset.UtcNow;
                if (remaining <= TimeSpan.Zero) break;
                await Task.Delay(remaining < TimeSpan.FromDays(20) ? remaining : TimeSpan.FromDays(20), cooldown.Token);
            }
            if (generation == _generation && ReferenceEquals(_cooldown, cooldown) && _owner?.Invoke() == true)
            {
                // Re-enable explicit commands only; expiry never dispatches a request.
                NotifyState();
            }
        }
        catch (OperationCanceledException) when (cooldown.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_cooldown, cooldown)) _cooldown = null;
            cooldown.Dispose();
        }
    }

    private void NotifyState()
    {
        foreach (var name in new[] { nameof(IsLoading), nameof(HasError), nameof(Error), nameof(IsAccessDenied),
            nameof(HasPrevious), nameof(TotalCount), nameof(CollectionVersion), nameof(RetryAt), nameof(CanRead),
            nameof(CanLoadMore), nameof(CanLoadPrevious) })
        {
            OnPropertyChanged(name);
        }
    }
}
