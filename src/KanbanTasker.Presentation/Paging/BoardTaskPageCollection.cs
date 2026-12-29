using System.Collections.ObjectModel;
using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Paging;

/// <summary>Owns a board query and independent, bounded column windows, never a complete task catalog.</summary>
public sealed class BoardTaskPageCollection : IDisposable
{
    // Ordinary warm cache policy, not a heap limit: interaction/read/recovery pins may overflow it.
    public const int MaximumWarmTaskWindows = 8;
    private readonly Dictionary<string, long> _taskWindowUse = new(StringComparer.Ordinal);
    private long _taskWindowUseSequence;
    private bool _trimmingTaskWindows;
    private Func<BoardColumnSummaryDto, bool> _protectTaskWindow = _ => false;
    private Func<BoardColumnWindowBookmark?> _columnBookmark = () => null;
    private readonly SemaphoreSlim _readCapacity = new(4);
    private readonly Dictionary<string, BoardColumnTaskPages> _columns = new(StringComparer.Ordinal);
    private IClientBoardTaskPageReader? _reader;
    private ClientBillingAccountContext? _account;
    private Func<bool>? _isOwnerCurrent;
    private TaskSearchOptions _query = new();
    private int _workspaceId;
    private int _boardId;
    private long _generation;
    private bool _disposed;
    private Dictionary<string, int> _taskAnchors = new();
    private Dictionary<string, int> _taskPrefixCounts = new();
    private readonly TimeProvider _timeProvider;
    private DateTimeOffset? _retryNotBefore;
    private bool _protectedResultsInvalidated;
    private Func<string, BoardTaskWindowBookmark?> _taskBookmark = _ => null;
    private readonly Dictionary<string, BoardTaskRecoveryWindow> _recoveryWindows = new(StringComparer.Ordinal);
    private readonly HashSet<string> _requiredRecoveryColumns = new(StringComparer.Ordinal);
    private IReadOnlySet<string> _deferredTaskColumns = new HashSet<string>();
    private Func<BoardColumnSummaryDto, bool> _allowEmptyHeaderProof = _ => true;

    public BoardTaskPageCollection(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        Catalog.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(Catalog.RequiresRefresh) && Catalog.RequiresRefresh && !Catalog.IsAccessDenied)
                RevisionChanged?.Invoke(this, EventArgs.Empty);
        };
    }

    public string DefaultCategory { get; private set; } = "Open";
    public int? FirstConfiguredColumnId { get; private set; }
    public bool IsAnchoredWindow { get; private set; }
    public bool IsAccessDenied => _protectedResultsInvalidated || Catalog.IsAccessDenied || Columns.Any(column => column.Tasks.IsAccessDenied);
    public long OwnershipVersion => _generation;
    public DateTimeOffset? RetryNotBefore => IsCurrent(_generation) && !IsAccessDenied ? _retryNotBefore : null;
    public TimeSpan CooldownRemaining
    {
        get
        {
            var now = _timeProvider.GetUtcNow();
            return RetryNotBefore is { } deadline && deadline > now ? deadline - now : TimeSpan.Zero;
        }
    }
    public bool IsReadCooldownActive => CooldownRemaining > TimeSpan.Zero;

    public BoardColumnWindowCollection Catalog { get; } = new();
    public bool UsesEffectiveColumns => _reader is IClientEffectiveBoardPageReader;
    public bool HasUnassignedTasks => UsesEffectiveColumns && Catalog.TotalCount == 0 && Catalog.MatchedTaskCount > 0;
    public ObservableCollection<BoardColumnTaskPages> Columns { get; } = [];
    public int WarmTaskWindowCount => Columns.Count(column => column.Tasks.Items.Count > 0);
    public int RetainedTaskCount => Columns.Sum(column => column.Tasks.Items.Count);
    public int ProtectedTaskWindowCount => Columns.Count(column => column.Tasks.Items.Count > 0 && IsTaskWindowProtected(column));
    public int ProtectedTaskWindowOverflow => Math.Max(0, ProtectedTaskWindowCount - MaximumWarmTaskWindows);
    public int InFlightTaskReadCount => 4 - _readCapacity.CurrentCount;
    public event EventHandler? Changed;
    public event EventHandler? RevisionChanged;
    public event EventHandler? CooldownChanged;
    public event EventHandler<BoardTaskReadFailure>? TaskReadFailed;

    public void Reset(IClientBoardTaskPageReader reader, int workspaceId, int boardId,
        TaskSearchOptions query, ClientBillingAccountContext account, Func<bool> isOwnerCurrent,
        BoardColumnPageAnchor? columnAnchor = null, IReadOnlyDictionary<string, int>? taskAnchors = null,
        int catalogPrefixCount = 0, IReadOnlyDictionary<string, int>? taskPrefixCounts = null, bool preserveReadCooldown = false,
        Func<string, BoardTaskWindowBookmark?>? taskBookmark = null,
        Func<BoardColumnWindowBookmark?>? columnBookmark = null,
        IReadOnlySet<string>? deferredTaskColumns = null,
        Func<BoardColumnSummaryDto, bool>? allowEmptyHeaderProof = null,
        Func<BoardColumnSummaryDto, bool>? protectTaskWindow = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var keepCooldown = preserveReadCooldown && ReferenceEquals(_reader, reader) && _workspaceId == workspaceId
            && _boardId == boardId && _account == account
            && System.Text.Json.JsonSerializer.Serialize(_query) == System.Text.Json.JsonSerializer.Serialize(query);
        _generation++;
        _recoveryWindows.Clear();
        _requiredRecoveryColumns.Clear();
        _taskWindowUse.Clear();
        _taskWindowUseSequence = 0;
        _protectedResultsInvalidated = false;
        FirstConfiguredColumnId = null;
        ClearColumns();
        if (!keepCooldown) _retryNotBefore = null;
        _reader = reader;
        _workspaceId = workspaceId;
        _boardId = boardId;
        _query = CopyQuery(query);
        _account = account;
        _isOwnerCurrent = isOwnerCurrent;
        _taskAnchors = taskAnchors is null ? new Dictionary<string, int>() : new Dictionary<string, int>(taskAnchors);
        _taskPrefixCounts = taskPrefixCounts is null ? new Dictionary<string, int>() : new Dictionary<string, int>(taskPrefixCounts);
        _taskBookmark = taskBookmark ?? (_ => null);
        _deferredTaskColumns = deferredTaskColumns ?? new HashSet<string>();
        _allowEmptyHeaderProof = allowEmptyHeaderProof ?? (_ => true);
        _protectTaskWindow = protectTaskWindow ?? (_ => false);
        _columnBookmark = columnBookmark ?? (() => null);
        IsAnchoredWindow = columnAnchor is not null || _taskAnchors.Count > 0;
        var generation = _generation;
        var catalogQuery = CopyQuery(_query);
        var catalogPageSize = RefreshPageSize(catalogPrefixCount);
        if (reader is IClientEffectiveBoardPageReader effectiveReader)
        {
            Catalog.ResetBounded(async (window, token) =>
            {
                var page = await ReadGuardedAsync(() => effectiveReader.ReadEffectiveBoardColumnsPageAsync(workspaceId,
                    boardId, CopyQuery(catalogQuery), new() { Cursor = window.Cursor, PageSize = BoardColumnWindowCollection.PageSize },
                    window.AnchorColumnId, window.BeforeColumnId, token, account), generation, window.Cursor, token);
                if (page.Items.Any(row => row.BoardId != boardId || row.Id <= 0 || row.GroupKey.Length > 0
                    || row.TaskCount < 0 || row.DefaultCategory is null || row.FirstConfiguredColumnId is not > 0)
                    || page.Items.Any(row => row.FirstConfiguredColumnId != page.Items[0].FirstConfiguredColumnId
                        || row.DefaultCategory != page.Items[0].DefaultCategory))
                    throw new InvalidOperationException("The configured headers do not match this board.");
                if (page.Items.Count > 0 && IsCurrent(generation))
                {
                    DefaultCategory = page.Items[0].DefaultCategory!;
                    FirstConfiguredColumnId = page.Items[0].FirstConfiguredColumnId;
                }
                else if (page.TotalCount == 0 && IsCurrent(generation)) FirstConfiguredColumnId = null;
                return page;
            }, () => IsCurrent(generation), columnBookmark ?? (() => null), columnAnchor?.AnchorColumnId, catalogPrefixCount);
            Changed?.Invoke(this, EventArgs.Empty);
            CooldownChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        Catalog.Reset(async (cursor, token) =>
        {
            Task<PageDto<BoardColumnSummaryDto>> Read(string? next) => ReadGuardedAsync(() => columnAnchor is null
                ? reader.ReadBoardColumnsPageAsync(workspaceId, boardId, CopyQuery(catalogQuery), new PageRequest { Cursor = next, PageSize = catalogPageSize }, token, account)
                : reader is IClientBoardAnchorPageReader anchoredReader
                    ? anchoredReader.ReadAnchoredBoardColumnsPageAsync(workspaceId, boardId, CopyQuery(catalogQuery),
                        new PageRequest { Cursor = next, PageSize = catalogPageSize }, columnAnchor, token, account)
                    : throw new InvalidOperationException("The board column window is not supported by this reader."), generation, next, token);
            var page = await ReadRefreshPrefixAsync(Read, cursor, catalogPrefixCount, ColumnIdentity, token);
            if (page.Items.Any(row => row.BoardId != boardId || row.TaskCount < 0 || string.IsNullOrWhiteSpace(row.GroupKey)))
                throw new InvalidOperationException("The column page does not match this board.");
            if (cursor is null)
            {
                var defaultCategory = page.Items.FirstOrDefault()?.DefaultCategory ?? (page.Items.Count == 0 ? "Open" : null);
                if (string.IsNullOrWhiteSpace(defaultCategory) || page.Items.Any(row => row.DefaultCategory != defaultCategory))
                    throw new InvalidOperationException("The backend did not supply the board's authoritative default column.");
                if (IsCurrent(generation)) DefaultCategory = defaultCategory;
            }
            return page;
        }, () => IsCurrent(generation));
        Changed?.Invoke(this, EventArgs.Empty);
        CooldownChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task LoadColumnsAsync()
    {
        var generation = _generation;
        await Catalog.LoadMoreAsync();
        if (IsCurrent(generation)) PublishColumns(generation);
    }

    internal void ConfigureAutomaticRecovery(IReadOnlyDictionary<string, BoardTaskRecoveryWindow> windows)
    {
        _recoveryWindows.Clear();
        foreach (var (identity, recovery) in windows) _recoveryWindows.Add(identity, recovery);
        foreach (var (identity, count) in _taskPrefixCounts)
            if (count > 0) _requiredRecoveryColumns.Add(identity);
    }

    internal async Task LoadInitialTasksAsync(BoardColumnTaskPages column)
    {
        var generation = _generation;
        var plannedBookmark = _taskBookmark(ColumnIdentity(column.Summary));
        if (column.IsDeferred && !column.Tasks.IsLoading && column.Tasks.CollectionVersion is null)
            ResetColumnTasks(column, generation, null);
        await column.Tasks.LoadMoreAsync();
        var identity = ColumnIdentity(column.Summary);
        if (!IsCurrent(generation) || !_columns.TryGetValue(identity, out var current) || !ReferenceEquals(current, column)
            || column.Tasks.IsAccessDenied) return;
        if (column.IsDeferred && column.DeferredPublicationRejected
            && DeferredBookmarkChanged(column, plannedBookmark))
        {
            ResetColumnTasks(column, generation, null);
            await column.Tasks.LoadMoreAsync();
            if (!IsCurrent(generation) || !_columns.TryGetValue(identity, out current) || !ReferenceEquals(current, column)) return;
        }
        if (_recoveryWindows.TryGetValue(identity, out var recovery))
        {
            if (recovery.IsPublished) column.Tasks.AcceptPublication = null;
            else if (recovery.TryReplan())
            {
                ResetColumnTasks(column, generation, recovery);
                await column.Tasks.LoadMoreAsync();
                if (recovery.IsPublished) column.Tasks.AcceptPublication = null;
            }
        }
        if (column.Tasks.CollectionVersion == Catalog.CollectionVersion && !column.Tasks.HasError
            && !column.Tasks.RequiresRefresh)
        {
            column.IsDeferred = false;
            column.Tasks.AcceptPublication = null;
        }
        RetireRecoveryRequirement(column, generation);
        if (TrimOffscreenTaskWindows()) Changed?.Invoke(this, EventArgs.Empty);
    }

    private bool DeferredBookmarkChanged(BoardColumnTaskPages column, BoardTaskWindowBookmark? planned)
    {
        var latest = _taskBookmark(ColumnIdentity(column.Summary));
        return latest?.TaskId != planned?.TaskId
            || !(latest?.PinnedTaskIds ?? new HashSet<int>()).SetEquals(planned?.PinnedTaskIds ?? new HashSet<int>());
    }

    private void RetireRecoveryRequirement(BoardColumnTaskPages column, long generation)
    {
        var identity = ColumnIdentity(column.Summary);
        if (IsCurrent(generation) && _columns.TryGetValue(identity, out var current) && ReferenceEquals(current, column)
            && column.Tasks.CollectionVersion == Catalog.CollectionVersion && !column.Tasks.HasError
            && !column.Tasks.RequiresRefresh && !column.Tasks.IsAccessDenied
            && (!_recoveryWindows.TryGetValue(identity, out var recovery) || recovery.IsPublished))
        {
            _requiredRecoveryColumns.Remove(identity);
            _recoveryWindows.Remove(identity);
        }
    }

    public async Task RefreshAsync()
    {
        var generation = _generation;
        await Catalog.RefreshAsync();
        if (IsCurrent(generation)) PublishColumns(generation);
    }

    public async Task LoadPreviousColumnsAsync()
    {
        var generation = _generation;
        await Catalog.LoadPreviousAsync();
        if (IsCurrent(generation)) PublishColumns(generation);
    }

    public Task<PageDto<TaskSummaryDto>> ReadMoveDestinationAsync(BoardColumnTaskPages column, int? anchorTaskId,
        CancellationToken cancellationToken) => ReadMoveDestinationAsync(column.Summary, anchorTaskId, cancellationToken);

    public async Task<PageDto<TaskSummaryDto>> ReadMoveDestinationAsync(BoardColumnSummaryDto column, int? anchorTaskId,
        CancellationToken cancellationToken, bool unfiltered = false)
    {
        var generation = _generation;
        await _readCapacity.WaitAsync(cancellationToken);
        try
        {
            if (!IsCurrent(generation) || column.BoardId != _boardId) throw new OperationCanceledException();
            var query = unfiltered ? new TaskSearchOptions { BoardId = _boardId, Archive = "active", Sort = "manual", TimeZoneId = _query.TimeZoneId } : CopyQuery(_query);
            if (UsesEffectiveColumns) query.EffectiveColumnId = column.Id > 0 ? column.Id : null;
            else query.ColumnGroup = column.GroupKey;
            query.AnchorTaskId = anchorTaskId;
            var result = await ReadGuardedAsync(() => _reader!.ReadTasksPageAsync(_workspaceId, query,
                new PageRequest { PageSize = 3 }, cancellationToken, _account!), generation, null, cancellationToken);
            if (!IsCurrent(generation)) throw new OperationCanceledException();
            if (!IsValidRefreshPage(result, row => row.Id) || result.Items.Count > 3
                || result.Items.Any(row => row.BoardId != _boardId
                    || !UsesEffectiveColumns && !(string.IsNullOrWhiteSpace(row.Category) ? DefaultCategory : row.Category.Trim())
                        .Equals(column.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("The destination proof does not match this column.");
            return result;
        }
        finally { _readCapacity.Release(); }
    }

    public void InvalidateProtectedResults()
    {
        _generation++;
        _protectedResultsInvalidated = true;
        Catalog.Clear();
        ClearColumns();
        Changed?.Invoke(this, EventArgs.Empty);
        CooldownChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<IReadOnlyList<TaskTagDto>> ReadSelectedTagsAsync(IClientTaskTagSelectionReader reader,
        IReadOnlyList<string> names, CancellationToken cancellationToken)
    {
        var generation = _generation;
        var workspaceId = _workspaceId;
        var account = _account!;
        var result = await ReadGuardedAsync(() => reader.ReadSelectedTagsAsync(workspaceId, names, cancellationToken, account),
            generation, null, cancellationToken);
        if (!IsCurrent(generation)) throw new OperationCanceledException();
        return result;
    }

    public void VerifyReadOrWriteCooldown()
    {
        VerifyReadCooldown();
        if (_requiredRecoveryColumns.Any(identity => !_columns.TryGetValue(identity, out var column)
            || column.Tasks.CollectionVersion != Catalog.CollectionVersion || column.Tasks.HasError || column.Tasks.RequiresRefresh))
            throw new InvalidOperationException("The board's saved position needs read-only recovery before another move. Refresh the board.");
    }

    private void VerifyReadCooldown()
    {
        if (!IsCurrent(_generation)) throw new OperationCanceledException();
        var now = _timeProvider.GetUtcNow();
        if (_retryNotBefore is { } deadline && deadline > now)
            throw new KanbanApiException(HttpStatusCode.TooManyRequests, "Wait before retrying board results.", "rate_limited", retryAfter: deadline - now);
    }

    public void RecordCurrentOwnerThrottle(KanbanApiException exception)
    {
        if (exception.StatusCode != HttpStatusCode.TooManyRequests || !IsCurrent(_generation)) return;
        var now = _timeProvider.GetUtcNow();
        var delay = exception.RetryAfter is { } supplied && supplied >= TimeSpan.Zero ? supplied : TimeSpan.FromSeconds(60);
        var retryAt = delay > DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + delay;
        if (_retryNotBefore is null || retryAt > _retryNotBefore)
        {
            _retryNotBefore = retryAt;
            CooldownChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void PublishColumns(long generation)
    {
        IReadOnlyList<BoardColumnSummaryDto> summaries = HasUnassignedTasks
            ? [new(0, _boardId, "Unassigned tasks — create a column", "", 0, 0, 300, "", false, false, false,
                Catalog.MatchedTaskCount!.Value) { DefaultCategory = DefaultCategory }]
            : Catalog.Items.ToArray();
        var liveKeys = summaries.Select(ColumnIdentity).ToHashSet(StringComparer.Ordinal);
        // Only a complete authorized header collection proves a former header absent.
        // A partial forward/reverse header window must not erase unresolved recovery proof.
        if (Catalog.IsComplete) _requiredRecoveryColumns.RemoveWhere(identity => !liveKeys.Contains(identity));
        foreach (var stale in _columns.Keys.Where(key => !liveKeys.Contains(key)).ToList())
        {
            var evicted = _columns[stale];
            _columns.Remove(stale);
            _taskWindowUse.Remove(stale);
            Columns.Remove(evicted);
            evicted.Dispose();
        }

        var desired = new List<BoardColumnTaskPages>();
        foreach (var summary in summaries)
        {
            var identity = ColumnIdentity(summary);
            if (!_columns.TryGetValue(identity, out var column))
            {
                column = CreateColumn(summary, generation);
                _columns.Add(identity, column);
            }
            else
            {
                if (column.CollectionVersion != Catalog.CollectionVersion)
                {
                    _columns.Remove(identity);
                    column.Dispose();
                    column = CreateColumn(summary, generation);
                    _columns[identity] = column;
                }
                else column.Summary = summary;
            }
            desired.Add(column);
        }
        for (var index = Columns.Count - 1; index >= 0; index--)
            if (!desired.Contains(Columns[index])) Columns.RemoveAt(index);
        for (var index = 0; index < desired.Count; index++)
        {
            var oldIndex = Columns.IndexOf(desired[index]);
            if (oldIndex < 0) Columns.Insert(index, desired[index]);
            else if (oldIndex != index) Columns.Move(oldIndex, index);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private BoardColumnTaskPages CreateColumn(BoardColumnSummaryDto summary, long generation)
    {
        var column = new BoardColumnTaskPages(summary, Catalog.CollectionVersion!);
        column.IsDeferred = _deferredTaskColumns.Contains(ColumnIdentity(summary));
        _recoveryWindows.TryGetValue(ColumnIdentity(summary), out var recovery);
        ResetColumnTasks(column, generation, recovery);
        column.Tasks.WindowChanged += (_, _) => column.NeedsViewportRestore = true;
        column.Tasks.ReadFailed += (_, failure) =>
        {
            if (IsCurrent(generation) && _columns.TryGetValue(ColumnIdentity(summary), out var current)
                && ReferenceEquals(current, column)) TaskReadFailed?.Invoke(this, failure);
        };
        column.Tasks.StateChanged += (_, _) =>
        {
            if (IsCurrent(generation) && _columns.TryGetValue(ColumnIdentity(summary), out var current)
                && ReferenceEquals(current, column))
            {
                if (_trimmingTaskWindows) return;
                if (column.Tasks.Items.Count > 0) _taskWindowUse[ColumnIdentity(column.Summary)] = ++_taskWindowUseSequence;
                TrimOffscreenTaskWindows();
                Changed?.Invoke(this, EventArgs.Empty);
                if (column.Tasks.RequiresRefresh && !column.Tasks.IsAccessDenied)
                    RevisionChanged?.Invoke(this, EventArgs.Empty);
            }
        };
        return column;
    }

    private bool IsTaskWindowProtected(BoardColumnTaskPages column)
    {
        var identity = ColumnIdentity(column.Summary);
        var taskPins = _taskBookmark(identity)?.PinnedTaskIds;
        return column.Tasks.IsLoading || column.Tasks.HasError || column.Tasks.RequiresRefresh || column.Tasks.IsAccessDenied
            || _requiredRecoveryColumns.Contains(identity) || _recoveryWindows.ContainsKey(identity)
            || _protectTaskWindow(column.Summary) || _columnBookmark()?.PinnedColumnIds.Contains(column.Summary.Id) == true
            || taskPins is not null && column.Tasks.Items.Any(row => taskPins.Contains(row.Id));
    }

    private bool TrimOffscreenTaskWindows()
    {
        if (_trimmingTaskWindows || !UsesEffectiveColumns || !IsCurrent(_generation)
            || Catalog.IsLoading || Catalog.HasError || Catalog.RequiresRefresh || IsAccessDenied) return false;
        var victims = Columns.Where(column => column.Tasks.Items.Count > 0 && !IsTaskWindowProtected(column))
            .OrderBy(column => _taskWindowUse.GetValueOrDefault(ColumnIdentity(column.Summary))).ToArray();
        var remaining = WarmTaskWindowCount;
        var changed = false;
        _trimmingTaskWindows = true;
        try
        {
            foreach (var column in victims)
            {
                if (remaining <= MaximumWarmTaskWindows) break;
                if (IsTaskWindowProtected(column)) continue;
                var identity = ColumnIdentity(column.Summary);
                var bookmark = _taskBookmark(identity)?.TaskId;
                // Keep one independently authorized neighbor for the existing missing-anchor recovery.
                var rows = column.Tasks.Items.ToArray();
                var index = Array.FindIndex(rows, row => row.Id == bookmark);
                var neighbor = index < 0 ? rows.FirstOrDefault() : rows.ElementAtOrDefault(index + 1) ?? rows.ElementAtOrDefault(index - 1);
                if (neighbor is not null) _taskAnchors[identity] = neighbor.Id;
                _taskPrefixCounts[identity] = 0;
                column.IsDeferred = true;
                column.DeferredAnchorRecoveryUsed = false;
                column.ProvenMissingAnchor = null;
                ResetColumnTasks(column, _generation, null);
                _taskWindowUse.Remove(identity);
                remaining--;
                changed = true;
            }
        }
        finally
        {
            _trimmingTaskWindows = false;
        }
        return changed;
    }

    private void ResetColumnTasks(BoardColumnTaskPages column, long generation, BoardTaskRecoveryWindow? recovery)
    {
        var summary = column.Summary;
        var version = Catalog.CollectionVersion!;
        var reader = _reader!;
        var account = _account!;
        var workspaceId = _workspaceId;
        var query = CopyQuery(_query);
        query.BoardId = _boardId;
        if (UsesEffectiveColumns) query.EffectiveColumnId = summary.Id > 0 ? summary.Id : null;
        else query.ColumnGroup = summary.GroupKey;
        if (_taskAnchors.TryGetValue(ColumnIdentity(summary), out var anchorTaskId)) query.AnchorTaskId = anchorTaskId;
        if (recovery is not null) query.AnchorTaskId = recovery.Origin;
        var prefixCount = recovery?.RetainedCount ?? _taskPrefixCounts.GetValueOrDefault(ColumnIdentity(summary));
        if (column.IsDeferred)
        {
            query.AnchorTaskId = _taskBookmark(ColumnIdentity(summary))?.TaskId ?? query.AnchorTaskId;
            if (column.ProvenMissingAnchor is { } missing && query.AnchorTaskId == missing)
                query.AnchorTaskId = _taskAnchors.GetValueOrDefault(ColumnIdentity(summary));
            prefixCount = 0;
        }
        var emptyProofAvailable = CanUseEmptyHeaderProof(summary, query, recovery);
        async Task<PageDto<TaskSummaryDto>> ReadAuthorizedWindowAsync(BoardTaskWindowRead window, CancellationToken token)
        {
            await _readCapacity.WaitAsync(token);
            try
            {
                if (!IsCurrent(generation)) throw new OperationCanceledException();
                var readQuery = CopyQuery(query);
                readQuery.AnchorTaskId = window.AnchorTaskId;
                readQuery.BeforeTaskId = window.BeforeTaskId;
                PageDto<TaskSummaryDto> page;
                try
                {
                    page = await ReadGuardedAsync(() => reader.ReadTasksPageAsync(workspaceId, readQuery,
                        new PageRequest { Cursor = window.Cursor, PageSize = BoardTaskWindowCollection.PageSize }, token, account),
                        generation, window.Cursor, token);
                }
                catch (KanbanApiException missing) when (column.IsDeferred && !column.DeferredAnchorRecoveryUsed
                    && missing is { StatusCode: HttpStatusCode.NotFound, Code: "paging_resource_not_found" }
                    && window.Cursor is null && window.AnchorTaskId is not null && UsesEffectiveColumns)
                {
                    page = await ReadDeferredAnchorRecoveryAsync(column, readQuery, generation, version, missing, token);
                }
                if (page.Items.Any(row => row.BoardId != summary.BoardId))
                    throw new InvalidOperationException("The task page does not match this board.");
                if (page.CollectionVersion != version)
                    throw new KanbanApiException(HttpStatusCode.Conflict, "The board changed. Refresh the board.", "paging_collection_changed");
                return page;
            }
            finally { _readCapacity.Release(); }
        }
        column.Tasks.Reset(async (window, token) =>
        {
            if (emptyProofAvailable && IsUnanchoredInitialRead(window))
            {
                var empty = ReadEmptyHeaderProof(generation, version, token);
                emptyProofAvailable = false;
                return empty;
            }
            return await ReadAuthorizedWindowAsync(window, token);
        }, () => IsCurrent(generation) && _columns.TryGetValue(ColumnIdentity(summary), out var current) && ReferenceEquals(current, column),
            () => _taskBookmark(ColumnIdentity(summary)), query.AnchorTaskId, prefixCount);
        if (recovery is not null) column.Tasks.AcceptPublication = recovery.Accept;
        else if (column.IsDeferred)
        {
            column.DeferredPublicationRejected = false;
            column.Tasks.AcceptPublication = rows => AcceptDeferredPublication(column, rows);
        }
    }

    private bool CanUseEmptyHeaderProof(BoardColumnSummaryDto summary, TaskSearchOptions query,
        BoardTaskRecoveryWindow? recovery) => UsesEffectiveColumns && summary.Id > 0 && summary.TaskCount == 0
        && query.AnchorTaskId is null && recovery is null && _allowEmptyHeaderProof(summary);

    private static bool IsUnanchoredInitialRead(BoardTaskWindowRead window) =>
        window.Cursor is null && window.AnchorTaskId is null && window.BeforeTaskId is null;

    private PageDto<TaskSummaryDto> ReadEmptyHeaderProof(long generation, string version, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsCurrent(generation) || IsAccessDenied || Catalog.HasError || Catalog.RequiresRefresh || Catalog.CollectionVersion != version)
            throw new OperationCanceledException();
        VerifyReadCooldown();
        // The authorized header is the complete filtered count under this revision.
        // Its caller consumes this proof once; later explicit recovery performs a read.
        return new([], null, version, 0);
    }

    private async Task<PageDto<TaskSummaryDto>> ReadDeferredAnchorRecoveryAsync(BoardColumnTaskPages column,
        TaskSearchOptions taskQuery, long generation, string version, KanbanApiException missing, CancellationToken token)
    {
        column.DeferredAnchorRecoveryUsed = true;
        var proof = await ReadDeferredHeaderProofAsync(column, generation, version, missing, token);
        VerifyDeferredOwner(column, generation, token);
        var missingId = taskQuery.AnchorTaskId!.Value;
        var latest = _taskBookmark(ColumnIdentity(column.Summary))?.TaskId;
        var replacement = latest is { } visible && visible != missingId ? visible
            : _taskAnchors.GetValueOrDefault(ColumnIdentity(column.Summary));
        PageDto<TaskSummaryDto> page;
        if (proof.TaskCount == 0) page = new([], null, version, 0);
        else
        {
            if (replacement <= 0 || replacement == missingId) throw missing;
            var query = CopyQuery(taskQuery);
            query.AnchorTaskId = replacement;
            page = await ReadGuardedAsync(() => _reader!.ReadTasksPageAsync(_workspaceId, query,
                new() { PageSize = BoardTaskWindowCollection.PageSize }, token, _account!), generation, null, token);
        }
        VerifyDeferredOwner(column, generation, token);
        column.ProvenMissingAnchor = missingId;
        return page;
    }

    private async Task<BoardColumnSummaryDto> ReadDeferredHeaderProofAsync(BoardColumnTaskPages column,
        long generation, string version, KanbanApiException missing, CancellationToken token)
    {
        try
        {
            var reader = (IClientEffectiveBoardPageReader)_reader!;
            var page = await ReadGuardedAsync(() => reader.ReadEffectiveBoardColumnsPageAsync(_workspaceId, _boardId,
                CopyQuery(_query), new() { PageSize = 1 }, column.Summary.Id, null, token, _account!), generation, null, token);
            VerifyDeferredOwner(column, generation, token);
            if (page.CollectionVersion != version) throw ChangedRefreshPrefix();
            var header = page.Items.SingleOrDefault();
            if (!page.IsAnchoredWindow || !MatchesDeferredHeaderAuthority(header, column))
                throw missing;
            return header;
        }
        catch (OperationCanceledException) { throw; }
        catch (KanbanApiException error) when (error.StatusCode == HttpStatusCode.Conflict) { throw; }
        catch (Exception) { throw missing; }
    }

    private bool MatchesDeferredHeaderAuthority(
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] BoardColumnSummaryDto? header,
        BoardColumnTaskPages column) =>
        header is not null && header.Id == column.Summary.Id && header.BoardId == _boardId
        && header.GroupKey.Length == 0 && header.TaskCount >= 0
        && header.FirstConfiguredColumnId == FirstConfiguredColumnId && header.DefaultCategory == DefaultCategory;

    private void VerifyDeferredOwner(BoardColumnTaskPages column, long generation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsCurrent(generation) || IsAccessDenied || !_columns.TryGetValue(ColumnIdentity(column.Summary), out var current)
            || !ReferenceEquals(current, column)) throw new OperationCanceledException();
    }

    private bool AcceptDeferredPublication(BoardColumnTaskPages column, IReadOnlyList<TaskSummaryDto> rows)
    {
        var bookmark = _taskBookmark(ColumnIdentity(column.Summary));
        var protectedIds = bookmark?.PinnedTaskIds.AsEnumerable() ?? [];
        if (bookmark?.TaskId is { } visible) protectedIds = protectedIds.Append(visible);
        var returned = rows.Select(row => row.Id).ToHashSet();
        column.DeferredPublicationRejected = protectedIds.Any(id => id != column.ProvenMissingAnchor && !returned.Contains(id));
        return !column.DeferredPublicationRejected;
    }

    private bool IsCurrent(long generation) => !_disposed && generation == _generation && _isOwnerCurrent?.Invoke() == true;

    private async Task<T> ReadGuardedAsync<T>(Func<Task<T>> read, long generation, string? cursor, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsCurrent(generation)) throw new OperationCanceledException();
        ValidateContinuationLink(cursor);
        VerifyReadCooldown();
        try { return await read(); }
        catch (KanbanApiException exception) when (exception.StatusCode == HttpStatusCode.BadRequest
            && exception.Code == "paging_cursor_invalid" && cursor is { Length: > 0 and <= 4096 } && IsCurrent(generation))
        {
            // Expiry, tampering and binding mismatch share this code. Discard the rejected
            // continuation; only fresh authorized reads may recover the current board prefix.
            throw new InvalidBoardContinuationException(exception);
        }
        catch (KanbanApiException exception) when (exception.StatusCode == HttpStatusCode.TooManyRequests)
        {
            if (IsCurrent(generation))
            {
                RecordCurrentOwnerThrottle(exception);
            }
            throw;
        }
    }

    private static int RefreshPageSize(int prefixCount) => prefixCount > 0 ? Math.Clamp(prefixCount, 1, 100) : 50;

    // Rehydrate only the already-owned prefix. Yield after each two bounded requests;
    // neither a partial prefix nor its cursor is published during staging.
    private static async Task<PageDto<T>> ReadRefreshPrefixAsync<T, TKey>(Func<string?, Task<PageDto<T>>> read,
        string? cursor, int prefixCount, Func<T, TKey> identity, CancellationToken token) where TKey : notnull
    {
        var first = await read(cursor);
        ValidateContinuationLink(first.NextCursor);
        if (!IsValidRefreshPage(first, identity)) throw ChangedRefreshPrefix();
        if (cursor is not null || prefixCount <= first.Items.Count || first.NextCursor is null) return first;
        var items = first.Items.ToList();
        var identities = items.Select(identity).ToHashSet();
        var nextCursor = first.NextCursor;
        var seenCursors = new HashSet<string>(StringComparer.Ordinal);
        var requests = 1;
        while (items.Count < prefixCount && nextCursor is not null)
        {
            token.ThrowIfCancellationRequested();
            if (requests % 2 == 0) await Task.Yield();
            token.ThrowIfCancellationRequested();
            if (!seenCursors.Add(nextCursor)) throw new InvalidOperationException("The board continuation links repeat.");
            var page = await read(nextCursor);
            token.ThrowIfCancellationRequested();
            ValidateContinuationLink(page.NextCursor);
            if (page.NextCursor == nextCursor) throw new InvalidOperationException("The board continuation links repeat.");
            if (!IsValidRefreshPage(page, identity) || page.CollectionVersion != first.CollectionVersion
                || page.IsAnchoredWindow != first.IsAnchoredWindow
                || page.Items.Any(item => !identities.Add(identity(item)))) throw ChangedRefreshPrefix();
            items.AddRange(page.Items);
            nextCursor = page.NextCursor;
            requests++;
        }
        return first with { Items = items, NextCursor = nextCursor };
    }

    private static bool IsValidRefreshPage<T, TKey>(PageDto<T> page, Func<T, TKey> identity) where TKey : notnull =>
        page.Items.Count <= 100 && !string.IsNullOrWhiteSpace(page.CollectionVersion) && page.TotalCount is not < 0
        && (page.NextCursor is null || !string.IsNullOrWhiteSpace(page.NextCursor) && page.Items.Count > 0)
        && page.Items.Select(identity).Distinct().Count() == page.Items.Count;

    private static KanbanApiException ChangedRefreshPrefix() => new(HttpStatusCode.Conflict,
        "The board changed. Refresh the board.", "paging_collection_changed");

    private static void ValidateContinuationLink(string? cursor)
    {
        if (cursor is not null && (string.IsNullOrWhiteSpace(cursor) || cursor.Length > 4096))
            throw new InvalidOperationException("The board continuation link is invalid.");
    }

    private sealed class InvalidBoardContinuationException(KanbanApiException cause) : Exception(cause.Message, cause);
    internal static bool IsInvalidContinuation(Exception error) => error is InvalidBoardContinuationException;
    public static string ColumnIdentity(BoardColumnSummaryDto column) => $"{column.Id}:{column.GroupKey}";

    internal static string DescribePageError(Exception exception) => exception switch
    {
        KanbanApiException { StatusCode: HttpStatusCode.NotFound, Code: "paging_resource_not_found" }
            => "The saved position is no longer available. Choose Start of board.",
        KanbanApiException => "Could not load more results. Try again.",
        HttpRequestException or KanbanApiUnavailableException or TimeoutException
            => "Kanban Tasker could not reach the cloud service. Check your connection and try again.",
        _ => "Could not load more results. Try again."
    };

    private static TaskSearchOptions CopyQuery(TaskSearchOptions query) => new()
    {
        Query = query.Query, BoardId = query.BoardId, ColumnGroup = query.ColumnGroup,
        Priority = query.Priority, IncludeArchived = query.IncludeArchived, Archive = query.Archive,
        Sort = query.Sort, TimeZoneId = query.TimeZoneId, From = query.From, To = query.To,
        AnchorTaskId = query.AnchorTaskId, BeforeTaskId = query.BeforeTaskId,
        EffectiveColumnId = query.EffectiveColumnId
    };

    public void CancelPendingReads()
    {
        _generation++;
        _retryNotBefore = null;
        Catalog.CancelPendingRead();
        foreach (var column in Columns) column.Tasks.CancelPendingRead();
        CooldownChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearColumns()
    {
        foreach (var column in Columns) column.Dispose();
        Columns.Clear();
        _columns.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _generation++;
        Catalog.Dispose();
        ClearColumns();
        // In-flight readers release this semaphore after transport cancellation; do not dispose it early.
    }
}

public sealed class BoardColumnTaskPages(BoardColumnSummaryDto summary, string collectionVersion) : IDisposable
{
    public BoardColumnSummaryDto Summary { get; internal set; } = summary;
    public string CollectionVersion { get; } = collectionVersion;
    public bool NeedsViewportRestore { get; internal set; }
    internal bool IsDeferred { get; set; }
    internal bool DeferredPublicationRejected { get; set; }
    internal bool DeferredAnchorRecoveryUsed { get; set; }
    internal int? ProvenMissingAnchor { get; set; }
    public BoardTaskWindowCollection Tasks { get; } = new();
    public void Dispose() => Tasks.Dispose();
}
