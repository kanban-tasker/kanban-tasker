using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    private readonly Dictionary<string, KanbanBoardColumn> _pagedColumns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BoardColumnTaskPages> _pagedCommandOwners = new(StringComparer.Ordinal);
    private readonly Dictionary<int, (TaskSummaryDto Summary, PresentationTask Task, KanbanTaskCard Card)> _pagedCards = [];
    private bool _usesTaskPages;
    private string? _lastTaskPageQuery;
    private Action<Action>? _lastTaskPageOwner;
    private readonly HashSet<string> _restoreTaskWindows = new(StringComparer.Ordinal);
    private bool _preserveTaskWindows;
    private BoardColumnPageAnchor? _restoreColumnAnchor;
    private bool _restoreBoardStart;
    private BoardColumnPageAnchor? _retainedCatalogOrigin;
    private readonly Dictionary<string, int> _retainedTaskOrigins = new(StringComparer.Ordinal);
    private readonly Dictionary<int, PendingCardMove> _pendingCardMoves = [];
    private readonly Dictionary<int, PendingCardMove> _savedCardMoveReceipts = [];
    private long _cardMoveOwnershipGeneration;
    private long _taskPageRefreshGeneration;
    private bool _automaticTaskPageRefreshUsed;
    private object? _automaticTaskPageRecoveryAttempt;
    private long _receiptTaskPageGeneration = -1;
    public long CardMoveOwnershipGeneration => _cardMoveOwnershipGeneration;

    private sealed class PendingCardMove(KanbanCardMoveRequest request, KanbanTaskCard card,
        Action<Action>? owner, string? revision, string? queryKey, long queryGeneration)
    {
        public KanbanCardMoveRequest Request { get; set; } = request;
        public KanbanTaskCard Card { get; } = card;
        public Action<Action>? Owner { get; } = owner;
        public string? Revision { get; } = revision;
        public string? SubmittedRevision { get; set; }
        public string? QueryKey { get; } = queryKey;
        public long QueryGeneration { get; } = queryGeneration;
        public bool Saved { get; set; }
        public bool ReceiptAccepted { get; set; }
        public bool ReceiptProjected { get; set; }
        public bool NeedsReadRecovery { get; set; }
        public long ResolvedAtRefreshGeneration { get; set; }
    }

    public bool HasPendingCardMove(int taskId) => _pendingCardMoves.ContainsKey(taskId);

    public BoardTaskPageCollection BoardTaskPages { get; } = new();
    public bool UsesTaskPages => _usesTaskPages && UsesActivityPaging;
    public IAsyncRelayCommand LoadMoreBoardColumnsCommand { get; private set; } = null!;
    public IAsyncRelayCommand LoadPreviousBoardColumnsCommand { get; private set; } = null!;
    public IAsyncRelayCommand RefreshBoardTaskPagesCommand { get; private set; } = null!;
    public IAsyncRelayCommand ShowFirstBoardColumnsCommand { get; private set; } = null!;
    public string BoardColumnPageSummary => BoardTaskPages.Catalog.TotalCount is long count
        ? $"Showing {BoardColumns.Count:N0} of {count:N0} columns" : string.Empty;
    public string BoardPagingError => BoardTaskPages.Catalog.Error;
    public bool HasBoardPagingError => BoardTaskPages.Catalog.HasError;
    public bool IsBoardAnchoredWindow => UsesTaskPages && !BoardTaskPages.UsesEffectiveColumns && BoardTaskPages.Catalog.HasEarlierResults;

    private void InitializeTaskPageCommands()
    {
        LoadMoreBoardColumnsCommand = new AsyncRelayCommand<object?>(async parameter =>
        {
            PrepareBoardTaskScrollRead(parameter, BoardTaskPages.Catalog);
            await BoardTaskPages.LoadColumnsAsync();
        }, _ => UsesTaskPages && BoardTaskPages.Catalog.CanLoadMore);
        LoadPreviousBoardColumnsCommand = new AsyncRelayCommand<object?>(async parameter =>
        {
            PrepareBoardTaskScrollRead(parameter, BoardTaskPages.Catalog.CanLoadPrevious,
                BoardTaskPages.Catalog.HasError, BoardTaskPages.Catalog.CollectionVersion);
            await BoardTaskPages.LoadPreviousColumnsAsync();
        }, _ => UsesTaskPages && BoardTaskPages.Catalog.CanLoadPrevious);
        RefreshBoardTaskPagesCommand = new AsyncRelayCommand(async () =>
        {
            if (!CanRetryBoardRead) return;
            var commit = _commitPageOwner;
            await RefreshBoardTaskQueryAsync();
            if (ReferenceEquals(commit, _commitPageOwner) && _isPageOwnerCurrent?.Invoke() == true
                && !BoardTaskPages.IsAccessDenied) await RefreshPagedTagColorsAsync(force: true);
        },
            () => UsesTaskPages && !BoardTaskPages.Catalog.IsLoading && CanRetryBoardRead);
        ShowFirstBoardColumnsCommand = new AsyncRelayCommand(async () =>
        {
            if (!CanRetryBoardRead) return;
            await RefreshBoardTaskQueryCoreAsync(true);
        }, () => UsesTaskPages && !BoardTaskPages.Catalog.IsLoading && CanRetryBoardRead);
        BoardTaskPages.Changed += (_, _) => PublishBoardTaskPages();
        BoardTaskPages.RevisionChanged += (_, _) => _ = RecoverBoardTaskRevisionAsync();
        BoardTaskPages.Catalog.PropertyChanged += (_, _) => NotifyTaskPageCommands();
        BoardTaskPages.CooldownChanged += (_, _) => NotifyBoardCooldownFeedback();
    }

    private void NotifyTaskPageCommands()
    {
        LoadMoreBoardColumnsCommand.NotifyCanExecuteChanged();
        LoadPreviousBoardColumnsCommand.NotifyCanExecuteChanged();
        RefreshBoardTaskPagesCommand.NotifyCanExecuteChanged();
        ShowFirstBoardColumnsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(BoardColumnPageSummary));
        OnPropertyChanged(nameof(UsesTaskPages));
        OnPropertyChanged(nameof(BoardPagingError));
        OnPropertyChanged(nameof(HasBoardPagingError));
        OnPropertyChanged(nameof(IsBoardAnchoredWindow));
        NotifyBoardCooldownFeedback();
    }

    private TaskSearchOptions CaptureBoardTaskQuery() => new()
    {
        BoardId = Board.ID,
        Query = SearchQuery.Trim(),
        Archive = ShowArchive ? "archived" : "active",
        IncludeArchived = ShowArchive,
        Sort = SortMode switch { "Priority" => "priority", "Due date" => "due-date", _ => "manual" },
        TimeZoneId = TimeZoneInfo.Local.Id
    };

    private async Task InitializePagedBoardAsync(CancellationToken cancellationToken)
    {
        var configuration = await ((IClientBoardTaskSession)_cloudPageReader!).ReadEditorConfigurationAsync(
            _pageWorkspaceId, Board.ID, cancellationToken, _pageAccount!);
        cancellationToken.ThrowIfCancellationRequested();
        _commitPageOwner!(() =>
        {
            if (!UsesTaskPages) throw new OperationCanceledException();
            ApplyTagCatalog(configuration.Tags.OrderBy(tag => tag.Name).ToList());
        });
        await RefreshBoardTaskQueryAsync();
    }

    private Task RefreshBoardTaskQueryAsync() => RefreshBoardTaskQueryCoreAsync(false);

    private async Task RefreshBoardTaskQueryCoreAsync(bool fromStart, bool automaticRecovery = false)
    {
        if (!UsesTaskPages || _cloudPageReader is not IClientBoardTaskPageReader reader || _pageAccount is null) return;
        var commit = _commitPageOwner;
        var isOwnerCurrent = _isPageOwnerCurrent;
        var query = CaptureBoardTaskQuery();
        var queryKey = System.Text.Json.JsonSerializer.Serialize(query);
        var sameOwnerQuery = ReferenceEquals(commit, _lastTaskPageOwner) && _lastTaskPageQuery == queryKey;
        if (sameOwnerQuery && BoardTaskPages.IsReadCooldownActive) return;
        var refreshGeneration = ++_taskPageRefreshGeneration;
        bool IsCurrent() => UsesTaskPages && ReferenceEquals(commit, _commitPageOwner) && isOwnerCurrent?.Invoke() == true
            && refreshGeneration == _taskPageRefreshGeneration && queryKey == _lastTaskPageQuery;
        if (!automaticRecovery) _automaticTaskPageRefreshUsed = false;
        var preserve = !fromStart && sameOwnerQuery;
        if (_lastTaskPageQuery != queryKey) _cardMoveOwnershipGeneration++;
        foreach (var (id, move) in _savedCardMoveReceipts.ToArray())
            if (move.QueryGeneration != _cardMoveOwnershipGeneration || !ReferenceEquals(move.Owner, commit)) _savedCardMoveReceipts.Remove(id);
        var (columnBookmark, taskBookmarks) = CaptureBoardViewport(preserve);
        var catalogPrefixCount = preserve ? Math.Max(BoardTaskPages.Catalog.Items.Count, BoardColumns.Count) : 0;
        var taskPrefixCounts = CaptureRetainedTaskPrefixes(preserve);
        var deferredColumns = CaptureDeferredTaskColumns(preserve, taskBookmarks, taskPrefixCounts);
        var failedTaskColumns = BoardTaskPages.Columns.Where(column => column.Tasks.HasError || column.Tasks.RequiresRefresh)
            .Select(column => BoardTaskPageCollection.ColumnIdentity(column.Summary)).ToHashSet(StringComparer.Ordinal);
        var recoveryWindows = automaticRecovery && preserve ? CaptureAutomaticTaskRecoveryWindows(taskPrefixCounts) : null;
        var serverColumnAnchor = CaptureRetainedCatalogOrigin(preserve);
        _lastTaskPageOwner = commit;
        _lastTaskPageQuery = queryKey;
        _preserveTaskWindows = preserve;
        _restoreColumnAnchor = columnBookmark;
        _restoreBoardStart = !preserve;
        _restoreTaskWindows.Clear();
        foreach (var identity in taskBookmarks.Keys) _restoreTaskWindows.Add(identity);
        if (BoardTaskPages.UsesEffectiveColumns)
            foreach (var column in BoardColumns)
            {
                column.IsTaskWindowCurrent = false;
                if (!preserve) column.ResetTaskReadAdmission();
            }
        BoardTaskPages.Reset(reader, _pageWorkspaceId, Board.ID, query, _pageAccount, IsCurrent,
            serverColumnAnchor, _retainedTaskOrigins, catalogPrefixCount, taskPrefixCounts, preserveReadCooldown: sameOwnerQuery,
            taskBookmark: CaptureTaskWindowBookmark, columnBookmark: CaptureColumnWindowBookmark,
            deferredTaskColumns: deferredColumns,
            allowEmptyHeaderProof: summary => !failedTaskColumns.Contains(BoardTaskPageCollection.ColumnIdentity(summary))
                && !IsReceiptRecoveryColumn(summary),
            protectTaskWindow: summary => IsReceiptRecoveryColumn(summary)
                || _pagedColumns.TryGetValue(BoardTaskPageCollection.ColumnIdentity(summary), out var column)
                    && (column.IsTaskReadAdmitted || IsPinnedTaskColumn(column)));
        if (recoveryWindows is not null) BoardTaskPages.ConfigureAutomaticRecovery(recoveryWindows);
        await BoardTaskPages.LoadColumnsAsync();
        if (!IsCurrent()) return;
        if (!BoardTaskPages.Catalog.HasError) commit!(() => { if (IsCurrent()) LoadErrorMessage = string.Empty; });
        await Task.WhenAll(BoardTaskPages.Columns.Where((column, index) => ShouldPrimeTaskColumn(column, index,
            taskBookmarks, taskPrefixCounts)).Select(BoardTaskPages.LoadInitialTasksAsync));
    }

    private HashSet<string> CaptureDeferredTaskColumns(bool preserve, IReadOnlyDictionary<string, int> bookmarks,
        Dictionary<string, int> prefixes)
    {
        var deferred = new HashSet<string>(StringComparer.Ordinal);
        if (!preserve || !BoardTaskPages.UsesEffectiveColumns) return deferred;
        var hasMeasurement = BoardColumns.Any(column => column.HasMeasuredTaskViewport);
        var coldColumns = BoardTaskPages.Columns.Take(3)
            .Select(state => BoardTaskPageCollection.ColumnIdentity(state.Summary)).ToHashSet(StringComparer.Ordinal);
        foreach (var state in BoardTaskPages.Columns)
        {
            var identity = BoardTaskPageCollection.ColumnIdentity(state.Summary);
            if (!_pagedColumns.TryGetValue(identity, out var column) || column.IsTaskReadAdmitted
                || !hasMeasurement && coldColumns.Contains(identity)
                || IsPinnedTaskColumn(column) || IsReceiptRecoveryColumn(state)) continue;
            deferred.Add(identity);
            prefixes[identity] = 0;
            if (bookmarks.TryGetValue(identity, out var taskId))
            {
                var index = state.Tasks.Items.ToList().FindIndex(row => row.Id == taskId);
                var neighbor = index < 0 ? null : state.Tasks.Items.ElementAtOrDefault(index + 1)
                    ?? state.Tasks.Items.ElementAtOrDefault(index - 1);
                if (neighbor is not null) _retainedTaskOrigins[identity] = neighbor.Id;
                else _retainedTaskOrigins.TryAdd(identity, taskId);
            }
        }
        return deferred;
    }

    private bool ShouldPrimeTaskColumn(BoardColumnTaskPages state, int index,
        IReadOnlyDictionary<string, int> bookmarks, IReadOnlyDictionary<string, int> prefixes)
    {
        var identity = BoardTaskPageCollection.ColumnIdentity(state.Summary);
        if (!BoardTaskPages.UsesEffectiveColumns)
            return index < 3 || bookmarks.ContainsKey(identity) || prefixes.GetValueOrDefault(identity) > 0;
        if (_pagedColumns.TryGetValue(identity, out var column)
            && (column.IsTaskReadAdmitted || IsPinnedTaskColumn(column))) return true;
        return IsReceiptRecoveryColumn(state) || index < 3 && !BoardColumns.Any(column => column.HasMeasuredTaskViewport);
    }

    private static bool IsPinnedTaskColumn(KanbanBoardColumn column) =>
        column.IsInteractionPinned || column.Cards.Any(card => card.IsOpenInEditor);

    private void QueueCommittedCardMoveRecovery()
    {
        // Queue the read behind the committed write, before later moves can acquire
        // its gate. Keep the destination overlay; recovery never resubmits a write.
        if (_automaticTaskPageRecoveryAttempt is not null) return;
        _automaticTaskPageRefreshUsed = false;
        _ = RecoverBoardTaskRevisionAsync();
    }

    private async Task RecoverBoardTaskRevisionAsync()
    {
        if (!UsesTaskPages || _automaticTaskPageRefreshUsed) return;
        _automaticTaskPageRefreshUsed = true;
        var attempt = new object();
        _automaticTaskPageRecoveryAttempt = attempt;
        var commit = _commitPageOwner;
        var owner = _isPageOwnerCurrent;
        var query = _lastTaskPageQuery;
        var queryGeneration = _cardMoveOwnershipGeneration;
        var initiatingRefreshGeneration = _taskPageRefreshGeneration;
        var collectionOwnershipVersion = BoardTaskPages.OwnershipVersion;
        var generation = initiatingRefreshGeneration + 1;
        var acquired = false;
        bool IsInitiatingReadCurrent() => UsesTaskPages && ReferenceEquals(commit, _commitPageOwner)
            && owner?.Invoke() == true && query == _lastTaskPageQuery
            && queryGeneration == _cardMoveOwnershipGeneration && initiatingRefreshGeneration == _taskPageRefreshGeneration
            && collectionOwnershipVersion == BoardTaskPages.OwnershipVersion;
        try
        {
            // Receipt-producing writes must not invalidate a coherent prefix halfway through
            // its one bounded recovery. Queued writes resume normally; none are replayed here.
            await _cardMovePersistenceGate.WaitAsync();
            acquired = true;
            if (!IsInitiatingReadCurrent()) return;
            await RefreshBoardTaskQueryCoreAsync(false, automaticRecovery: true);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (UsesTaskPages && ReferenceEquals(commit, _commitPageOwner) && owner?.Invoke() == true
                && queryGeneration == _cardMoveOwnershipGeneration && query == _lastTaskPageQuery
                && generation == _taskPageRefreshGeneration)
                LoadErrorMessage = $"Board results could not be refreshed. {exception.Message}";
        }
        finally
        {
            if (acquired) _cardMovePersistenceGate.Release();
            if (ReferenceEquals(attempt, _automaticTaskPageRecoveryAttempt)) _automaticTaskPageRecoveryAttempt = null;
        }
    }

    private void PrepareBoardTaskScrollRead<T, TKey>(object? parameter, IncrementalPageCollection<T, TKey> results)
        where TKey : notnull
        => PrepareBoardTaskScrollRead(parameter, results.CanLoadMore, results.HasError, results.CollectionVersion);

    private void PrepareBoardTaskScrollRead(object? parameter, BoardTaskWindowCollection results, bool preceding = false)
        => PrepareBoardTaskScrollRead(parameter, preceding ? results.CanLoadPrevious : results.CanLoadMore, results.HasError, results.CollectionVersion);

    private void PrepareBoardTaskScrollRead(object? parameter, BoardColumnWindowCollection results)
        => PrepareBoardTaskScrollRead(parameter, results.CanLoadMore, results.HasError, results.CollectionVersion);

    private BoardColumnWindowBookmark? CaptureColumnWindowBookmark()
    {
        var viewport = BoardColumns.FirstOrDefault(column => column.IsViewportAnchor);
        var pins = BoardColumns.Where(column => column.IsInteractionPinned || column.Cards.Any(card => card.IsOpenInEditor)
            || _pendingCardMoves.Values.Any(move => IsPendingMoveVisible(move)
                && (move.Request.SourceColumnId == column.Id || move.Request.TargetColumnId == column.Id)))
            .Select(column => column.Id).ToHashSet();
        return new(viewport?.Id, pins);
    }

    private void PrepareBoardTaskScrollRead(object? parameter, bool canRead, bool hasError, string? version)
    {
        // IncrementalScroll consumes real input before passing true. Restoration, initial
        // reads and recursive staging never replenish the combined 400/409 budget.
        if (parameter is not true || !UsesTaskPages || _isPageOwnerCurrent?.Invoke() != true
            || _automaticTaskPageRecoveryAttempt is not null || !canRead || hasError
            || version is null || BoardTaskPages.Catalog.IsLoading || BoardTaskPages.Catalog.HasError
            || BoardTaskPages.Catalog.RequiresRefresh || version != BoardTaskPages.Catalog.CollectionVersion
            || BoardTaskPages.Columns.Any(column => column.Tasks.HasError || column.Tasks.RequiresRefresh)) return;
        _automaticTaskPageRefreshUsed = false;
    }

    private BoardTaskWindowBookmark? CaptureTaskWindowBookmark(string identity)
    {
        if (!_pagedColumns.TryGetValue(identity, out var column)) return null;
        var pinned = _pendingCardMoves.Where(pair => !pair.Value.Saved && IsPendingMoveVisible(pair.Value))
            .Select(pair => pair.Key).ToHashSet();
        foreach (var card in column.Cards.Where(card => card.IsOpenInEditor))
            if (int.TryParse(card.Id, out var id)) pinned.Add(id);
        return new(column.ViewportTaskId, pinned);
    }

    private (BoardColumnPageAnchor? Column, Dictionary<string, int> Tasks) CaptureBoardViewport(bool preserve)
    {
        // UI bookmarks never decide where a server prefix begins.
        var taskBookmarks = new Dictionary<string, int>(StringComparer.Ordinal);
        BoardColumnPageAnchor? columnBookmark = null;
        if (!preserve) return (columnBookmark, taskBookmarks);
        var viewport = BoardColumns.FirstOrDefault(column => column.IsViewportAnchor) ?? BoardColumns.FirstOrDefault();
        foreach (var (identity, column) in _pagedColumns)
        {
            if (ReferenceEquals(column, viewport)) columnBookmark = column.Id == 0
                ? new(AnchorGroupKey: identity[(identity.IndexOf(':') + 1)..]) : new(column.Id);
            if (column.ViewportTaskId is { } missingId && (column.Cards.Count > 0 || column.IsTaskWindowCurrent)
                && !column.Cards.Any(card => card.Id == missingId.ToString()))
            {
                var state = BoardTaskPages.Columns.FirstOrDefault(row => BoardTaskPageCollection.ColumnIdentity(row.Summary) == identity);
                var oldIndex = state?.Tasks.Items.ToList().FindIndex(task => task.Id == missingId) ?? 0;
                var replacement = column.Cards.ElementAtOrDefault(Math.Clamp(oldIndex, 0, Math.Max(0, column.Cards.Count - 1)));
                column.ViewportTaskId = replacement is not null && int.TryParse(replacement.Id, out var id) ? id : null;
            }
            if (column.ViewportTaskId is > 0) taskBookmarks[identity] = column.ViewportTaskId.Value;
        }
        return (columnBookmark, taskBookmarks);
    }

    private BoardColumnPageAnchor? CaptureRetainedCatalogOrigin(bool preserve)
    {
        if (!preserve) return _retainedCatalogOrigin = null;
        if (BoardTaskPages.Catalog.Items.Count == 0) return _retainedCatalogOrigin;
        var first = BoardTaskPages.Catalog.Items[0];
        _retainedCatalogOrigin = !BoardTaskPages.Catalog.IsAnchoredWindow ? null : first.IsOrphan
            ? new(AnchorGroupKey: first.GroupKey) : new(first.Id);
        return _retainedCatalogOrigin;
    }

    private Dictionary<string, int> CaptureRetainedTaskPrefixes(bool preserve)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!preserve)
        {
            _retainedTaskOrigins.Clear();
            return counts;
        }
        foreach (var (identity, column) in _pagedColumns) counts[identity] = column.Cards.Count;
        foreach (var state in BoardTaskPages.Columns)
        {
            var identity = BoardTaskPageCollection.ColumnIdentity(state.Summary);
            var displayedCount = _pagedColumns.TryGetValue(identity, out var column) ? column.Cards.Count : 0;
            counts[identity] = Math.Max(state.Tasks.Items.Count, displayedCount);
            if (state.Tasks.Items.Count == 0) continue;
            if (!state.Tasks.IsAnchoredWindow) _retainedTaskOrigins.Remove(identity);
            else
            {
                var first = state.Tasks.Items.FirstOrDefault(task => !_pendingCardMoves.TryGetValue(task.Id, out var move)
                    || (BoardTaskPages.UsesEffectiveColumns ? string.Equals(move.Request.TargetColumn, state.Summary.Name, StringComparison.Ordinal)
                        : NormalizeCategory(move.Request.TargetColumn).Equals(NormalizeCategory(state.Summary.Name), StringComparison.OrdinalIgnoreCase)));
                if (first is not null) _retainedTaskOrigins[identity] = first.Id;
            }
        }
        return counts;
    }

    private Dictionary<string, BoardTaskRecoveryWindow> CaptureAutomaticTaskRecoveryWindows(IReadOnlyDictionary<string, int> prefixCounts)
    {
        var windows = new Dictionary<string, BoardTaskRecoveryWindow>(StringComparer.Ordinal);
        foreach (var state in BoardTaskPages.Columns)
        {
            var identity = BoardTaskPageCollection.ColumnIdentity(state.Summary);
            if (state.Tasks.Items.Count == 0) continue;
            var owned = state.Tasks.Items.ToArray();
            var ownedIds = owned.Select(row => row.Id).ToHashSet();
            var centered = CaptureTaskWindowBookmark(identity)?.TaskId is > 0 && !IsReceiptRecoveryColumn(state);
            int? origin = _retainedTaskOrigins.TryGetValue(identity, out var retainedOrigin) ? retainedOrigin : null;
            if (origin is { } id && (_pendingCardMoves.ContainsKey(id) || _savedCardMoveReceipts.ContainsKey(id))) origin = null;
            windows.Add(identity, new(owned, () => CaptureAutomaticRecoveryBookmark(identity, state.Summary, ownedIds),
                centered, origin, prefixCounts.GetValueOrDefault(identity)));
        }
        return windows;
    }

    private BoardTaskWindowBookmark? CaptureAutomaticRecoveryBookmark(string identity, BoardColumnSummaryDto column, IReadOnlySet<int> ownedIds)
    {
        var bookmark = CaptureTaskWindowBookmark(identity);
        if (bookmark is null) return null;
        // A queued cross-column move's destination overlay is not an authorized contiguous row.
        // Its original source row stays pinned; the independent pending projection stays owned.
        return new(bookmark.TaskId, bookmark.PinnedTaskIds.Where(id => !_pendingCardMoves.TryGetValue(id, out var move)
            || move.Saved || _pagedColumns[identity].Cards.Any(card => card.Id == id.ToString() && card.IsOpenInEditor)
            || ownedIds.Contains(id) && IsMoveSourceColumn(column, move.Request)).ToHashSet());
    }

    private bool IsMoveSourceColumn(BoardColumnSummaryDto column, KanbanCardMoveRequest request) => BoardTaskPages.UsesEffectiveColumns
        ? request.SourceColumnId == column.Id
        : NormalizeCategory(request.SourceColumn).Equals(NormalizeCategory(column.Name), StringComparison.OrdinalIgnoreCase);

    private bool IsReceiptRecoveryColumn(BoardColumnTaskPages column) =>
        IsReceiptRecoveryColumn(column.Summary);

    private bool IsReceiptRecoveryColumn(BoardColumnSummaryDto column) =>
        _pendingCardMoves.Values.Concat(_savedCardMoveReceipts.Values).Any(move => IsPendingMoveVisible(move)
            && (BoardTaskPages.UsesEffectiveColumns
                ? move.Request.SourceColumnId == column.Id || move.Request.TargetColumnId == column.Id
                : NormalizeCategory(move.Request.SourceColumn).Equals(NormalizeCategory(column.Name), StringComparison.OrdinalIgnoreCase)
                    || NormalizeCategory(move.Request.TargetColumn).Equals(NormalizeCategory(column.Name), StringComparison.OrdinalIgnoreCase)));

    private void PublishBoardTaskPages()
    {
        if (!UsesTaskPages || _commitPageOwner is null) return;
        try
        {
            _commitPageOwner(() =>
            {
                if (!UsesTaskPages) throw new OperationCanceledException();
                ReconcilePagedBoardColumns();
                NotifyTaskPageCommands();
            });
            _ = RefreshPagedTagColorsAsync();
        }
        catch (OperationCanceledException) { BoardTaskPages.CancelPendingReads(); }
    }

    private void ReconcilePagedBoardColumns()
    {
        if (BoardTaskPages.IsAccessDenied)
        {
            _pendingCardMoves.Clear();
            _savedCardMoveReceipts.Clear();
            _retainedTaskOrigins.Clear();
            _retainedCatalogOrigin = null;
            _restoreTaskWindows.Clear();
            _restoreColumnAnchor = null;
            BoardColumns.Clear();
            Board.Tasks.Clear();
            TaskDetails.Clear();
            _pagedCards.Clear();
            _pagedColumns.Clear();
            _pagedCommandOwners.Clear();
            Columns.Clear();
            ColumnNames.Clear();
            IsPaneOpen = false;
            LoadErrorMessage = "This board or saved position is no longer available. Refresh or choose Start of board.";
            return;
        }
        if (_preserveTaskWindows && BoardTaskPages.Catalog.Items.Count == 0 && !BoardTaskPages.Catalog.IsComplete) return;
        // Refresh reads retain the live controls while awaiting authority. Sample their latest
        // bookmark before publishing, not the older bookmark captured when the read began.
        if (_preserveTaskWindows && _restoreColumnAnchor is not null)
            _restoreColumnAnchor = CaptureBoardViewport(true).Column ?? _restoreColumnAnchor;
        RetireConfirmedCardMoves();
        var desiredColumns = new List<KanbanBoardColumn>();
        var liveTaskIds = new HashSet<int>();
        foreach (var state in BoardTaskPages.Columns)
        {
            var summary = state.Summary;
            var identity = BoardTaskPageCollection.ColumnIdentity(summary);
            if (!_pagedColumns.TryGetValue(identity, out var column))
            {
                column = new() { Id = summary.Id, Name = summary.Name, Position = summary.Position, MaxTaskLimit = summary.MaxTaskLimit };
                _pagedColumns[identity] = column;
            }
            column.Name = summary.Name;
            column.IsReadOnlyUnassigned = BoardTaskPages.UsesEffectiveColumns && summary.Id == 0;
            column.UsesBoundedHeaderWindow = BoardTaskPages.UsesEffectiveColumns;
            column.MaxTaskLimit = summary.MaxTaskLimit;
            if (!_pagedCommandOwners.TryGetValue(identity, out var commandOwner) || !ReferenceEquals(commandOwner, state))
            {
                _pagedCommandOwners[identity] = state;
                column.LoadMoreCommand = new AsyncRelayCommand<object?>(async parameter =>
                {
                    if (!BoardTaskPages.Columns.Contains(state)) return;
                    PrepareBoardTaskScrollRead(parameter, state.Tasks);
                    await BoardTaskPages.LoadInitialTasksAsync(state);
                }, _ => UsesTaskPages && BoardTaskPages.Columns.Contains(state) && state.Tasks.CanLoadMore);
                column.LoadPreviousCommand = new AsyncRelayCommand<object?>(async parameter =>
                {
                    if (!BoardTaskPages.Columns.Contains(state)) return;
                    PrepareBoardTaskScrollRead(parameter, state.Tasks, preceding: true);
                    await state.Tasks.LoadPreviousAsync();
                }, _ => UsesTaskPages && BoardTaskPages.Columns.Contains(state) && state.Tasks.CanLoadPrevious);
            }
            column.LoadMoreCommand?.NotifyCanExecuteChanged();
            column.LoadPreviousCommand?.NotifyCanExecuteChanged();
            column.RefreshCommand = RefreshBoardTaskPagesCommand;
            // A refresh stages fresh server pages without publishing an empty intermediate column.
            if (_preserveTaskWindows && !state.IsDeferred && state.Tasks.Items.Count == 0 && !state.Tasks.IsComplete)
            {
                foreach (var card in column.Cards) if (int.TryParse(card.Id, out var id)) liveTaskIds.Add(id);
            }
            else
            {
                var cards = state.Tasks.Items.Where(task => !_pendingCardMoves.TryGetValue(task.Id, out var move)
                    || move.ReceiptProjected || !IsPendingMoveVisible(move))
                    .Select(task => GetPagedCard(task, summary.Name, liveTaskIds)).ToList();
                ApplyPendingCardMoves(cards, summary, liveTaskIds);
                ReconcileRows(column.Cards, cards);
                if (!state.Tasks.HasError && !state.Tasks.IsLoading
                    && (_restoreTaskWindows.Remove(identity) || state.NeedsViewportRestore))
                {
                    state.NeedsViewportRestore = false;
                    column.RequestViewportRestore();
                }
            }
            column.UpdatePaging(ProjectedColumnCount(state), state.Tasks.IsLoading, state.Tasks.HasMore,
                state.Tasks.RequiresRefresh, state.Tasks.Error);
            column.IsTaskWindowCurrent = !BoardTaskPages.Catalog.HasError && !BoardTaskPages.Catalog.RequiresRefresh
                && state.Tasks.CollectionVersion == BoardTaskPages.Catalog.CollectionVersion
                && !state.Tasks.HasError && !state.Tasks.RequiresRefresh;
            if (column.IsTaskWindowCurrent && state.ProvenMissingAnchor is { } missing
                && column.ViewportTaskId == missing)
            {
                column.ViewportTaskId = state.Tasks.Items.FirstOrDefault()?.Id;
                column.RequestViewportRestore();
            }
            column.SharePagingErrorWithBoard(HasBoardCooldownNotice && state.Tasks.ErrorStatusCode == System.Net.HttpStatusCode.TooManyRequests);
            desiredColumns.Add(column);
        }
        ReconcileRows(BoardColumns, desiredColumns);
        RestoreCatalogViewport();
        PublishConfiguredColumnChoices();
        if (BoardTaskPages.Catalog.Items.Count > 0 || BoardTaskPages.Catalog.IsComplete)
        {
            var liveColumns = BoardTaskPages.Columns.Select(column => BoardTaskPageCollection.ColumnIdentity(column.Summary)).ToHashSet(StringComparer.Ordinal);
            foreach (var stale in _pagedColumns.Keys.Where(key => !liveColumns.Contains(key)).ToList())
            {
                _pagedColumns.Remove(stale);
                _pagedCommandOwners.Remove(stale);
            }
            foreach (var stale in _retainedTaskOrigins.Keys.Where(key => !liveColumns.Contains(key)).ToList()) _retainedTaskOrigins.Remove(stale);
            _restoreTaskWindows.RemoveWhere(key => !liveColumns.Contains(key));
        }
        foreach (var stale in _pagedCards.Keys.Where(id => !liveTaskIds.Contains(id) && !_pendingCardMoves.ContainsKey(id)).ToList())
            _pagedCards.Remove(stale);
        var loadedCards = desiredColumns.SelectMany(column => column.Cards).DistinctBy(card => card.Id).ToList();
        var tasks = loadedCards.Select(card => _pagedCards[int.Parse(card.Id)].Task).ToList();
        if (!BoardTaskPages.UsesEffectiveColumns)
            foreach (var card in loadedCards) _pagedCards[int.Parse(card.Id)].Task.Category = card.Category;
        ReconcileRows(Board.Tasks, tasks);
        ReconcileRows(TaskDetails, loadedCards);
        ReconcileEditorTagDisplay();
    }

    private void RetireConfirmedCardMoves()
    {
        foreach (var (id, pending) in _pendingCardMoves.ToArray())
        {
            if (!ReferenceEquals(pending.Owner, _commitPageOwner)
                || pending.Saved && (!IsPendingMoveVisible(pending) || HasConfirmedCardMove(pending)
                    || CanEvictProjectedMove(id, pending)))
                _pendingCardMoves.Remove(id);
        }
        foreach (var (id, receipt) in _savedCardMoveReceipts.ToArray())
            if (!IsPendingMoveVisible(receipt) || HasConfirmedCardMove(receipt) || CanEvictProjectedMove(id, receipt))
                _savedCardMoveReceipts.Remove(id);
    }

    private bool CanEvictProjectedMove(int id, PendingCardMove move) => move.ReceiptProjected
        && !move.Card.IsOpenInEditor && !BoardTaskPages.Columns.Any(column => column.Tasks.Items.Any(row => row.Id == id))
        && !(_preserveTaskWindows && BoardTaskPages.Columns.Any(state => state.Tasks.Items.Count == 0
            && !state.Tasks.IsComplete && _pagedColumns.TryGetValue(BoardTaskPageCollection.ColumnIdentity(state.Summary), out var column)
            && column.Cards.Any(card => card.Id == id.ToString())));

    private bool HasConfirmedCardMove(PendingCardMove pending)
    {
        var target = BoardTaskPages.Columns.FirstOrDefault(column => BoardTaskPages.UsesEffectiveColumns
            ? column.Summary.Id == pending.Request.TargetColumnId
            : NormalizeCategory(column.Summary.Name).Equals(NormalizeCategory(pending.Request.TargetColumn), StringComparison.OrdinalIgnoreCase));
        var source = BoardTaskPages.Columns.FirstOrDefault(column => BoardTaskPages.UsesEffectiveColumns
            ? column.Summary.Id == pending.Request.SourceColumnId
            : NormalizeCategory(column.Summary.Name).Equals(NormalizeCategory(pending.Request.SourceColumn), StringComparison.OrdinalIgnoreCase));
        bool IsFresh(BoardColumnTaskPages? column) => column is not null && !column.Tasks.HasError
            && column.Tasks.CollectionVersion == BoardTaskPages.Catalog.CollectionVersion
            && (pending.ReceiptAccepted ? column.Tasks.CollectionVersion != pending.SubmittedRevision
                && column.Tasks.CollectionVersion != pending.Revision
                : _taskPageRefreshGeneration > pending.ResolvedAtRefreshGeneration);
        // A later external move/delete is authoritative too; matching the desired membership
        // would otherwise keep resurrecting the saved optimistic card indefinitely.
        var sourceVerified = IsFresh(source) || BoardTaskPages.UsesEffectiveColumns && pending.Request.SourceColumnId == 0
            && pending.ReceiptAccepted && !BoardTaskPages.HasUnassignedTasks && !BoardTaskPages.Catalog.HasError
            && BoardTaskPages.Catalog.CollectionVersion is { } version && version != pending.Revision && version != pending.SubmittedRevision;
        return sourceVerified && IsFresh(target);
    }

    private void ApplyPendingCardMoves(List<KanbanTaskCard> cards, BoardColumnSummaryDto column, HashSet<int> liveIds)
    {
        foreach (var (id, pending) in _pendingCardMoves)
        {
            if (pending.ReceiptProjected || !IsPendingMoveVisible(pending)) continue;
            if (!(BoardTaskPages.UsesEffectiveColumns ? column.Id > 0 && string.Equals(column.Name, pending.Request.TargetColumn, StringComparison.Ordinal)
                : NormalizeCategory(column.Name).Equals(NormalizeCategory(pending.Request.TargetColumn), StringComparison.OrdinalIgnoreCase))) continue;
            var before = pending.Request.BeforeTaskId?.ToString();
            var after = pending.Request.AfterTaskId?.ToString();
            var index = before is null ? -1 : cards.FindIndex(card => card.Id == before);
            if (index < 0 && after is not null)
            {
                var preceding = cards.FindIndex(card => card.Id == after);
                if (preceding >= 0) index = preceding + 1;
            }
            if (index < 0) index = Math.Clamp(pending.Request.NewIndex, 0, cards.Count);
            pending.Card.Category = column.Name;
            cards.Insert(index, pending.Card);
            liveIds.Add(id);
        }
    }

    private long ProjectedColumnCount(BoardColumnTaskPages column)
    {
        var count = column.Summary.TaskCount;
        foreach (var pending in _pendingCardMoves.Values.Where(move => !move.ReceiptProjected && IsPendingMoveVisible(move)
            && (move.Revision == column.CollectionVersion || move.SubmittedRevision == column.CollectionVersion)))
        {
            if (BoardTaskPages.UsesEffectiveColumns)
            {
                if (!_pagedCards.TryGetValue(pending.Request.TaskId, out var saved)) continue;
                var first = BoardTaskPages.Columns.FirstOrDefault(state => state.Summary.Id == BoardTaskPages.FirstConfiguredColumnId);
                var unmapped = first is not null && pending.Request.SourceColumnId == first.Summary.Id
                    && !string.Equals(saved.Summary.Category, first.Summary.Name, StringComparison.Ordinal);
                var beforeMember = column.Summary.Id == 0 && pending.Request.SourceColumnId == 0
                    || string.Equals(saved.Summary.Category, column.Summary.Name, StringComparison.Ordinal)
                    || unmapped && column.Summary.Id == BoardTaskPages.FirstConfiguredColumnId;
                var afterMember = column.Summary.Id > 0 && string.Equals(pending.Request.TargetColumn, column.Summary.Name, StringComparison.Ordinal);
                count += (afterMember ? 1 : 0) - (beforeMember ? 1 : 0);
                continue;
            }
            var original = BoardTaskPages.Columns.FirstOrDefault(state => state.Tasks.Items.Any(task => task.Id == pending.Request.TaskId));
            var sourceName = original?.Summary.Name ?? pending.Request.SourceColumn;
            var source = NormalizeCategory(column.Summary.Name).Equals(NormalizeCategory(sourceName), StringComparison.OrdinalIgnoreCase);
            var target = NormalizeCategory(column.Summary.Name).Equals(NormalizeCategory(pending.Request.TargetColumn), StringComparison.OrdinalIgnoreCase);
            if (source != target) count += target ? 1 : -1;
        }
        return Math.Max(0, count);
    }

    private bool IsPendingMoveVisible(PendingCardMove move) => move.QueryKey == _lastTaskPageQuery
        && move.QueryGeneration == _cardMoveOwnershipGeneration && ReferenceEquals(move.Owner, _commitPageOwner);

    private void RestoreCatalogViewport()
    {
        if (BoardColumns.Count == 0 || BoardTaskPages.Catalog.HasError) return;
        if (_restoreBoardStart)
        {
            foreach (var column in BoardColumns)
            {
                column.IsViewportAnchor = ReferenceEquals(column, BoardColumns[0]);
                column.ViewportTaskId = null;
                column.ViewportTaskOffset = 0;
                column.IsViewportRestorePending = false;
            }
            _restoreBoardStart = false;
            BoardColumns[0].RequestViewportRestore();
            return;
        }
        if (_restoreColumnAnchor is not { } anchor) return;
        var state = BoardTaskPages.Columns.FirstOrDefault(column => anchor.AnchorColumnId is { } id
            ? column.Summary.Id == id && !column.Summary.IsOrphan
            : column.Summary.IsOrphan && column.Summary.GroupKey == anchor.AnchorGroupKey);
        if (state is null) return;
        var identity = BoardTaskPageCollection.ColumnIdentity(state.Summary);
        if (!_pagedColumns.TryGetValue(identity, out var selected)) return;
        foreach (var column in BoardColumns) column.IsViewportAnchor = ReferenceEquals(column, selected);
        _restoreColumnAnchor = null;
        // Empty columns still need their horizontal position restored, without a task request.
        if (!_restoreTaskWindows.Contains(identity)) selected.RequestViewportRestore();
    }

    private void PublishConfiguredColumnChoices()
    {
        var existing = Columns.ToDictionary(column => column.Id);
        var desired = new List<PresentationColumn>();
        foreach (var column in BoardTaskPages.Catalog.Items.Where(column => !column.IsOrphan))
        {
            if (!existing.TryGetValue(column.Id, out var model)) model = new(ToConfiguredColumn(column));
            model.ColumnName = column.Name;
            model.Position = column.Position;
            model.MaxTaskLimit = column.MaxTaskLimit;
            model.Width = column.Width;
            desired.Add(model);
        }
        ReconcileRows(Columns, desired);
        var names = desired.Select(column => column.ColumnName).Distinct(StringComparer.Ordinal).ToList();
        // Editing an off-page task must not clear its selected value while choices are still loading.
        if (IsPaneOpen && !string.IsNullOrWhiteSpace(CurrentTask.Category) && !names.Contains(CurrentTask.Category))
            names.Add(CurrentTask.Category);
        ReconcileRows(ColumnNames, names);
        OnPropertyChanged(nameof(HasColumns));
    }

    private KanbanTaskCard GetPagedCard(TaskSummaryDto summary, string columnName, HashSet<int> liveTaskIds)
    {
        liveTaskIds.Add(summary.Id);
        if (!_pagedCards.TryGetValue(summary.Id, out var saved) || !HasSameTaskSummary(saved.Summary, summary))
        {
            if (saved.Summary is not null && HasSameTaskSummary(
                saved.Summary with { Category = summary.Category, PositionKey = summary.PositionKey }, summary))
            {
                saved.Task.Category = summary.Category;
                saved.Task.PositionKey = summary.PositionKey;
                saved = (summary, saved.Task, saved.Card);
            }
            else
            {
                var task = new PresentationTask(summary) { Board = Board };
                var card = ToKanbanTaskCard(task);
                card.Category = columnName;
                saved = (summary, task, card);
            }
            _pagedCards[summary.Id] = saved;
        }
        saved.Card.IsOpenInEditor = _openEditorTaskId == summary.Id;
        saved.Card.Category = columnName;
        return saved.Card;
    }

    private static bool HasSameTaskSummary(TaskSummaryDto previous, TaskSummaryDto current) =>
        previous with { StepPreview = current.StepPreview, TagDisplay = current.TagDisplay } == current
        && previous.StepPreview.SequenceEqual(current.StepPreview)
        && (previous.TagDisplay is null ? current.TagDisplay is null
            : current.TagDisplay is not null && previous.TagDisplay.SequenceEqual(current.TagDisplay));

    private static void ReconcileRows<T>(ObservableCollection<T> target, IReadOnlyList<T> desired) where T : class
    {
        var retained = desired.ToHashSet();
        for (var index = target.Count - 1; index >= 0; index--)
            if (!retained.Contains(target[index])) target.RemoveAt(index);
        for (var index = 0; index < desired.Count; index++)
        {
            if (index >= target.Count) { target.Add(desired[index]); continue; }
            if (EqualityComparer<T>.Default.Equals(target[index], desired[index])) continue;
            var existing = target.IndexOf(desired[index]);
            if (existing < 0) target.Insert(index, desired[index]);
            else if (existing != index) target.Move(existing, index);
        }
    }
}
