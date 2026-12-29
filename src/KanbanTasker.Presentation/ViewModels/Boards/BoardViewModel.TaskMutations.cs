using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Api.Client;
using System.Net;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    private IClientBoardTaskSession RequireTaskSession()
    {
        if (!UsesTaskPages || _cloudPageReader is not IClientBoardTaskSession session || _pageAccount is null)
            throw new OperationCanceledException("The board account or workspace changed.");
        _commitPageOwner!(() => { });
        return session;
    }

    private void VerifyTaskEditor(PresentationTask task, long generation)
    {
        RequireTaskSession();
        if (generation != _taskEditGeneration || !ReferenceEquals(CurrentTask, task) || !IsPaneOpen)
            throw new OperationCanceledException("The task editor changed.");
    }

    private async Task SavePagedTaskAsync()
    {
        var editingTask = CurrentTask;
        var generation = _taskEditGeneration;
        var commit = _commitPageOwner;
        var owner = _isPageOwnerCurrent;
        bool IsCurrent() => ReferenceEquals(commit, _commitPageOwner) && owner?.Invoke() == true;
        void Verify()
        {
            if (!IsCurrent()) throw new OperationCanceledException();
            VerifyTaskEditor(editingTask, generation);
        }
        try
        {
            var session = RequireTaskSession();
            var workspaceId = _pageWorkspaceId;
            var account = _pageAccount!;
            Verify();
            var request = editingTask.ToTaskDTO(includeBoard: false);
            // Child collections have independent mutation endpoints; a loaded prefix is not a full replacement.
            request.Steps = [];
            var saved = await session.SaveOwnedTaskAsync(workspaceId, request, CancellationToken.None, account);
            Verify();
            commit!(() =>
            {
                Verify();
                editingTask.ID = saved.Id;
                editingTask.PositionKey = saved.PositionKey;
            });
            await SavePendingTaskDetailsAsync(Verify);
            Verify();
            var configuration = await session.ReadEditorConfigurationAsync(workspaceId, Board.ID, CancellationToken.None, account);
            commit!(() =>
            {
                Verify();
                ApplyTagCatalog(configuration.Tags.OrderBy(tag => tag.Name).ToList());
                InitializeSuggestedTags();
                TaskSaveErrorMessage = string.Empty;
                IsEditingTask = false;
                PaneTitle = string.Empty;
                IsPaneOpen = false;
            });
            await RefreshBoardTaskQueryAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (IsCurrent() && UsesTaskPages && generation == _taskEditGeneration && ReferenceEquals(CurrentTask, editingTask))
            {
                TaskSaveErrorMessage = $"Task could not be saved. {exception.Message}";
                IsPaneOpen = true;
            }
        }
    }

    private async Task MutatePagedTaskAsync(int taskId, bool delete)
    {
        var commit = _commitPageOwner;
        var owner = _isPageOwnerCurrent;
        var editingTask = CurrentTask;
        var editGeneration = _taskEditGeneration;
        bool IsCurrent() => UsesTaskPages && ReferenceEquals(commit, _commitPageOwner) && owner?.Invoke() == true;
        try
        {
            var session = RequireTaskSession();
            var workspaceId = _pageWorkspaceId;
            var account = _pageAccount!;
            if (delete) await session.DeleteOwnedTaskAsync(workspaceId, taskId, CancellationToken.None, account);
            else await session.ArchiveOwnedTaskAsync(workspaceId, taskId, CancellationToken.None, account);
            if (!IsCurrent()) return;
            commit!(() =>
            {
                if (!IsCurrent()) throw new OperationCanceledException();
                if (editGeneration == _taskEditGeneration && ReferenceEquals(CurrentTask, editingTask) && CurrentTask.ID == taskId)
                    IsPaneOpen = false;
            });
            await RefreshBoardTaskQueryAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (IsCurrent()) LoadErrorMessage = $"Task could not be updated. {exception.Message}";
        }
    }

    private async Task<bool> SavePagedBoardStepAsync(int taskId, int stepId, bool isComplete)
    {
        var session = RequireTaskSession();
        var workspaceId = _pageWorkspaceId;
        var account = _pageAccount!;
        var commit = _commitPageOwner;
        var owner = _isPageOwnerCurrent;
        void Verify()
        {
            if (!ReferenceEquals(commit, _commitPageOwner) || owner?.Invoke() != true) throw new OperationCanceledException();
        }
        var step = await RequireChildSession().ReadOwnedStepAsync(workspaceId, taskId, stepId, CancellationToken.None, account);
        Verify();
        step.IsComplete = isComplete;
        step.CompletedAt = isComplete ? DateTimeOffset.Now : null;
        await session.SetOwnedStepCompletionAsync(workspaceId, step, CancellationToken.None, account);
        Verify();
        return true;
    }

    private async Task<BoardColumnTaskPages> FindDestinationGroupAsync(string category, Action verify)
    {
        if (BoardTaskPages.UsesEffectiveColumns)
            throw new InvalidOperationException("Choose a configured column destination. Create a column if this board has none.");
        while (true)
        {
            verify();
            var match = BoardTaskPages.Columns.FirstOrDefault(column =>
                NormalizeCategory(column.Summary.Name).Equals(NormalizeCategory(category), StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
            if (!BoardTaskPages.Catalog.CanLoadMore || BoardTaskPages.Catalog.HasError)
                throw new InvalidOperationException("The destination column is unavailable. Refresh the board.");
            await BoardTaskPages.LoadColumnsAsync();
        }
    }

    private async Task MovePagedTaskToStartAsync(int taskId, string category, int? configuredColumnId = null)
    {
        await PersistPagedCardMoveAsync(new KanbanCardMoveRequest
        {
            TaskId = taskId, SourceColumn = Board.Tasks.FirstOrDefault(task => task.ID == taskId)?.Category ?? category,
            SourceColumnId = BoardTaskPages.Columns.FirstOrDefault(column => column.Tasks.Items.Any(row => row.Id == taskId))?.Summary.Id,
            TargetColumn = category, TargetColumnId = configuredColumnId, NewIndex = 0
        }, moveToStart: true, configuredColumnId);
    }

    private async Task<(BoardColumnSummaryDto Summary, string CollectionVersion)> ReadDestinationGroupAsync(
        string category, int? configuredColumnId, Action verify)
    {
        if (BoardTaskPages.UsesEffectiveColumns)
        {
            if (configuredColumnId is not > 0 || _cloudPageReader is not IClientEffectiveBoardPageReader effectiveReader)
                throw new InvalidOperationException("Choose a configured column destination. Create a column if this board has none.");
            var effectivePage = await effectiveReader.ReadEffectiveBoardColumnsPageAsync(_pageWorkspaceId, Board.ID,
                new() { BoardId = Board.ID, Archive = "active", Sort = "manual" }, new() { PageSize = 1 },
                configuredColumnId, null, CancellationToken.None, _pageAccount!);
            verify();
            var effective = effectivePage.Items.SingleOrDefault();
            if (!effectivePage.IsAnchoredWindow || effective?.Id != configuredColumnId || effective.BoardId != Board.ID
                || effective.GroupKey.Length != 0 || string.IsNullOrWhiteSpace(effectivePage.CollectionVersion))
                throw new InvalidOperationException("The selected column is no longer available.");
            return (effective, effectivePage.CollectionVersion);
        }
        if (configuredColumnId is null)
        {
            var loaded = await FindDestinationGroupAsync(category, verify);
            return (loaded.Summary, loaded.CollectionVersion);
        }
        if (_cloudPageReader is not IClientBoardAnchorPageReader reader)
            throw new InvalidOperationException("This backend does not support bounded column selection.");
        var page = await reader.ReadAnchoredBoardColumnsPageAsync(_pageWorkspaceId, Board.ID,
            new() { BoardId = Board.ID, Archive = "active", Sort = "manual" }, new() { PageSize = 1 },
            new(configuredColumnId), CancellationToken.None, _pageAccount!);
        verify();
        var selected = page.Items.SingleOrDefault();
        if (selected?.Id != configuredColumnId || selected.BoardId != Board.ID)
            throw new InvalidOperationException("The selected column is no longer available.");
        return (selected, page.CollectionVersion);
    }

    private async Task<bool> PersistPagedCardMoveAsync(KanbanCardMoveRequest request, bool moveToStart = false, int? configuredColumnId = null)
    {
        if (BoardTaskPages.UsesEffectiveColumns && !HasCurrentMoveSource(request.TaskId))
        {
            LoadErrorMessage = "The source column needs fresh results before moving this card. Refresh the column.";
            return false;
        }
        if (HasUnverifiedSavedCardMove() && _automaticTaskPageRecoveryAttempt is null)
        {
            LoadErrorMessage = "A saved card move needs read-only recovery. Refresh this board before moving another card.";
            return false;
        }
        var commit = _commitPageOwner;
        var owner = _isPageOwnerCurrent;
        PendingCardMove? pending = null;
        var writeDispatched = false;
        var queryKey = _lastTaskPageQuery;
        var queryGeneration = _cardMoveOwnershipGeneration;
        if (_pagedCards.TryGetValue(request.TaskId, out var saved) && owner?.Invoke() == true)
        {
            pending = new(request, saved.Card, commit, BoardTaskPages.Catalog.CollectionVersion, _lastTaskPageQuery, queryGeneration);
            _pendingCardMoves[request.TaskId] = pending;
            PublishBoardTaskPages();
        }
        bool IsCurrent() => ReferenceEquals(commit, _commitPageOwner) && owner?.Invoke() == true;
        bool IsQueryCurrent() => IsCurrent() && queryKey == _lastTaskPageQuery && queryGeneration == _cardMoveOwnershipGeneration;
        void Verify()
        {
            if (!IsCurrent()) throw new OperationCanceledException();
            RequireTaskSession();
        }
        await _cardMovePersistenceGate.WaitAsync();
        try
        {
            Verify();
            if (pending is null) throw new InvalidOperationException("The source card is no longer retained. Refresh the board before moving it.");
            if (HasUnverifiedSavedCardMove())
                throw new InvalidOperationException("A saved card move needs read-only recovery before another write.");
            BoardTaskPages.VerifyReadOrWriteCooldown();
            VerifyMoveSourceBeforeDispatch(request.TaskId);
            var session = RequireTaskSession();
            var workspaceId = _pageWorkspaceId;
            var boardId = Board.ID;
            var account = _pageAccount!;
            var group = await ReadDestinationGroupAsync(request.TargetColumn, request.TargetColumnId ?? configuredColumnId, Verify);
            Verify();
            string revision;
            if (moveToStart)
            {
                var proof = await BoardTaskPages.ReadMoveDestinationAsync(group.Summary, null, CancellationToken.None, unfiltered: true);
                Verify();
                if (proof.Items.All(row => row.Id == request.TaskId) && proof.NextCursor is not null)
                    throw new InvalidOperationException("The destination start is not complete. Refresh before moving this card.");
                request = new KanbanCardMoveRequest { TaskId = request.TaskId, SourceColumn = request.SourceColumn,
                    SourceColumnId = request.SourceColumnId, TargetColumnId = group.Summary.Id,
                    TargetColumn = group.Summary.Name, NewIndex = 0, BeforeTaskId = proof.Items.FirstOrDefault(row => row.Id != request.TaskId)?.Id };
                if (pending is not null) pending.Request = request;
                revision = proof.CollectionVersion;
            }
            else revision = await ReadCardMoveRevisionAsync(group, request, Verify);
            Verify();
            if (queryKey != _lastTaskPageQuery || queryGeneration != _cardMoveOwnershipGeneration)
                throw new OperationCanceledException("The card move query changed.");
            BoardTaskPages.VerifyReadOrWriteCooldown();
            var clientMoveId = Guid.NewGuid().ToString("N");
            VerifyMoveSourceBeforeDispatch(request.TaskId);
            if (pending is not null) pending.SubmittedRevision = revision;
            writeDispatched = true;
            var result = await session.MoveOwnedTaskAsync(workspaceId, boardId, request.TaskId, new()
            {
                Category = group.Summary.Name, ColumnGroup = BoardTaskPages.UsesEffectiveColumns ? null : group.Summary.GroupKey,
                EffectiveColumnId = BoardTaskPages.UsesEffectiveColumns ? group.Summary.Id : null,
                CollectionVersion = revision,
                BeforeTaskId = request.BeforeTaskId, AfterTaskId = request.AfterTaskId, ClientMoveId = clientMoveId
            }, CancellationToken.None, account);
            Verify();
            if (pending is not null) pending.Saved = true;
            if (!IsQueryCurrent())
            {
                if (pending is not null && _pendingCardMoves.GetValueOrDefault(request.TaskId) == pending) _pendingCardMoves.Remove(request.TaskId);
                return true;
            }
            var receiptAccepted = AcceptCardMoveReceipt(result, request, group, clientMoveId, pending);
            if (pending is not null)
            {
                pending.ResolvedAtRefreshGeneration = _taskPageRefreshGeneration;
                _savedCardMoveReceipts[request.TaskId] = pending;
            }
            if (!receiptAccepted)
                LoadErrorMessage = "The card move was saved, but its receipt could not be verified. Refresh this board to recover.";
            else
            {
                if (LoadErrorMessage.StartsWith("Card move could not be saved.", StringComparison.Ordinal)
                    || LoadErrorMessage.StartsWith("The card move", StringComparison.Ordinal)
                    || LoadErrorMessage.StartsWith("A saved card move", StringComparison.Ordinal)) LoadErrorMessage = string.Empty;
                PublishBoardTaskPages();
                if (result.RequiresColumnRefresh || pending?.NeedsReadRecovery == true)
                    QueueCommittedCardMoveRecovery();
                else if (moveToStart && HasActiveCardQuery) await RefreshBoardTaskQueryAsync();
            }
            return true;
        }
        catch (OperationCanceledException) when (writeDispatched && IsQueryCurrent())
        {
            return HoldUnknownCardMoveOutcome(request.TaskId, pending);
        }
        catch (OperationCanceledException)
        {
            RestorePreviousCardMove(request.TaskId, pending, IsQueryCurrent());
            return false;
        }
        catch (Exception exception)
        {
            if (writeDispatched && IsQueryCurrent() && IsUncertainWriteFailure(exception))
                return HoldUnknownCardMoveOutcome(request.TaskId, pending);
            RestorePreviousCardMove(request.TaskId, pending, IsQueryCurrent());
            if (IsQueryCurrent() && UsesTaskPages) SetBoardLoadFailure($"Card move could not be saved. {exception.Message}", exception);
            if (IsQueryCurrent() && exception is KanbanApiException { StatusCode: HttpStatusCode.TooManyRequests } throttled)
                BoardTaskPages.RecordCurrentOwnerThrottle(throttled);
            if (IsQueryCurrent() && exception is KanbanApiException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                or HttpStatusCode.NotFound or HttpStatusCode.PaymentRequired }) BoardTaskPages.InvalidateProtectedResults();
            return false;
        }
        finally { _cardMovePersistenceGate.Release(); }
    }

    private bool HasCurrentMoveSource(int taskId) => !BoardTaskPages.IsAccessDenied && !BoardTaskPages.Catalog.HasError
        && !BoardTaskPages.Catalog.RequiresRefresh && BoardTaskPages.Columns.Any(column =>
            column.Tasks.CollectionVersion == BoardTaskPages.Catalog.CollectionVersion
            && !column.Tasks.HasError && !column.Tasks.RequiresRefresh
            && column.Tasks.Items.Any(task => task.Id == taskId));

    private void VerifyMoveSourceBeforeDispatch(int taskId)
    {
        if (BoardTaskPages.UsesEffectiveColumns && !HasCurrentMoveSource(taskId))
            throw new InvalidOperationException("The source column needs fresh results before moving this card.");
    }

    private bool HasUnverifiedSavedCardMove() => _savedCardMoveReceipts.Values.Any(move => IsPendingMoveVisible(move)
        && (!move.ReceiptAccepted || move.NeedsReadRecovery));
    private static bool IsUncertainWriteFailure(Exception exception) =>
        exception is not KanbanApiException { StatusCode: { } status } || (int)status >= 500;

    private bool HoldUnknownCardMoveOutcome(int taskId, PendingCardMove? attempt)
    {
        if (attempt is not null)
        {
            attempt.Saved = true;
            attempt.ResolvedAtRefreshGeneration = _taskPageRefreshGeneration;
            _savedCardMoveReceipts[taskId] = attempt;
        }
        LoadErrorMessage = "The card move outcome is unknown. Refresh this board to recover before moving another card.";
        return true;
    }

    private void RestorePreviousCardMove(int taskId, PendingCardMove? attempt, bool isQueryCurrent)
    {
        if (attempt is null || _pendingCardMoves.GetValueOrDefault(taskId) != attempt) return;
        var previous = _savedCardMoveReceipts.GetValueOrDefault(taskId);
        if (isQueryCurrent && previous is { Saved: true }) _pendingCardMoves[taskId] = previous;
        else _pendingCardMoves.Remove(taskId);
        if (isQueryCurrent) PublishBoardTaskPages();
    }

    private async Task<string> ReadCardMoveRevisionAsync((BoardColumnSummaryDto Summary, string CollectionVersion) destination, KanbanCardMoveRequest request, Action verify)
    {
        if (_receiptTaskPageGeneration != _taskPageRefreshGeneration)
            return destination.CollectionVersion;
        var proof = await BoardTaskPages.ReadMoveDestinationAsync(destination.Summary, request.AfterTaskId, CancellationToken.None);
        verify();
        var neighbors = proof.Items.Where(row => row.Id != request.TaskId).Select(row => row.Id).ToArray();
        var valid = (request.AfterTaskId, request.BeforeTaskId) switch
        {
            ({ } after, { } before) => neighbors.Length >= 2 && neighbors[0] == after && neighbors[1] == before,
            (null, { } before) => neighbors.FirstOrDefault() == before,
            ({ } after, null) => neighbors.Length == 1 && neighbors[0] == after && proof.NextCursor is null,
            (null, null) => neighbors.Length == 0 && proof.NextCursor is null
        };
        if (!valid) throw new InvalidOperationException("The destination changed. Refresh the board before moving this card.");
        return proof.CollectionVersion;
    }

    private bool AcceptCardMoveReceipt(MoveTaskResultDto result, KanbanCardMoveRequest request, (BoardColumnSummaryDto Summary, string CollectionVersion) group,
        string clientMoveId, PendingCardMove? pending)
    {
        if (result.ClientMoveId != clientMoveId || result.Task.Id != request.TaskId || result.Task.BoardId != Board.ID
            || !(BoardTaskPages.UsesEffectiveColumns ? string.Equals(result.Task.Category, group.Summary.Name, StringComparison.Ordinal)
                : NormalizeCategory(result.Task.Category).Equals(NormalizeCategory(group.Summary.Name), StringComparison.OrdinalIgnoreCase))
            || result.AffectedTasks.Any(row => row.Id <= 0)
            || result.AffectedTasks.Select(row => row.Id).Distinct().Count() != result.AffectedTasks.Count) return false;
        if (pending is null) return false;
        pending.ReceiptAccepted = true;
        _receiptTaskPageGeneration = _taskPageRefreshGeneration;
        if (_pendingCardMoves.GetValueOrDefault(request.TaskId) == pending) pending.Card.Category = group.Summary.Name;
        foreach (var changed in result.AffectedTasks.Append(new TaskOrderDto
            { Id = result.Task.Id, Category = result.Task.Category, PositionKey = result.Task.PositionKey }))
        {
            if (!_pagedCards.TryGetValue(changed.Id, out var saved)) continue;
            saved.Task.PositionKey = changed.PositionKey;
        }
        if (!HasActiveCardQuery)
        {
            pending.ReceiptProjected = ProjectCardMoveReceipt(result, request);
            pending.NeedsReadRecovery = !pending.ReceiptProjected;
        }
        if (result.RequiresColumnRefresh || BoardTaskPages.UsesEffectiveColumns && request.SourceColumnId == 0)
            pending.NeedsReadRecovery = true;
        // A receipt proves this write, not a new page revision/cursor. Retain placement
        // independently until coherent authorized page reads supersede these base pages.
        return true;
    }
}
