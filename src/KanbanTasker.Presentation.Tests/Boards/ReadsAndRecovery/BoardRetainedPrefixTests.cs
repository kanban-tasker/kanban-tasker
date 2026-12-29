using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Theory]
    [InlineData(200, "none")]
    [InlineData(300, "none")]
    [InlineData(200, "catalog")]
    [InlineData(200, "second-task-page")]
    [InlineData(200, "denied")]
    public async Task ExplicitRecoveryAfterReceiptKeepsOwnedPrefixAndLocalViewportWithoutServerAnchors(int retainedRows, string failure)
    {
        var moved = false;
        var failReads = failure != "none";
        var writes = 0;
        var refreshedCursors = new List<string?>();
        var model = PagedBoardModel(method =>
        {
            Assert.Equal(nameof(IClientBoardTaskSession.MoveOwnedTaskAsync), method.Name);
            writes++;
            moved = true;
            return Task.FromResult(new MoveTaskResultDto { Task = new TaskDto { Id = 77, BoardId = 7, Category = "Open" },
                ClientMoveId = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]).ClientMoveId });
        }, columnRead: method =>
        {
            Assert.Equal(nameof(IClientBoardTaskPageReader.ReadBoardColumnsPageAsync), method.Name);
            if (moved && failReads && failure == "catalog")
                return Task.FromException<PageDto<BoardColumnSummaryDto>>(ThrottledRead());
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", 1000)], null, moved ? "v2" : "v1", 1));
        }, taskRead: _ =>
        {
            var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
            var page = Assert.IsType<PageRequest>(TestProxy.CurrentArguments[2]);
            Assert.Null(query.AnchorTaskId);
            var offset = page.Cursor is null ? 0 : int.Parse(page.Cursor);
            if (moved)
            {
                refreshedCursors.Add(page.Cursor);
                Assert.Equal(50, page.PageSize);
                if (failReads && failure == "second-task-page" && offset == 100)
                    return Task.FromException<PageDto<TaskSummaryDto>>(ThrottledRead());
                if (failReads && failure == "denied" && offset == 100)
                    return Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException(HttpStatusCode.Forbidden, "Denied", "forbidden"));
            }
            var ids = Enumerable.Range(1, 1000).ToList();
            if (moved)
            {
                ids.Remove(77);
                ids.Insert(80, 77);
            }
            var rows = ids.Skip(offset).Take(page.PageSize).Select(id => MoveSummary("Open") with { Id = id, Title = $"Card {id}", PositionKey = id * 1024 }).ToArray();
            return Task.FromResult(new PageDto<TaskSummaryDto>(rows, (offset + rows.Length).ToString(), moved ? "v2" : "v1", offset == 0 ? 1000 : null));
        });
        await model.InitializeAsync();
        var column = Assert.Single(model.BoardColumns);
        while (column.Cards.Count < retainedRows) await column.LoadMoreCommand!.ExecuteAsync(null);
        column.IsViewportAnchor = true;
        column.ViewportTaskId = 17;
        column.ViewportTaskOffset = 12;
        var draft = model.CurrentTask;
        draft.Title = "Unsaved full editor";
        draft.Description = "Keep notes";
        draft.Tags.Add("Draft tag");
        draft.RecurrenceKind = "Weekly";
        draft.Steps.Add(new TaskStepDto { Title = "Unsaved step" });
        var originalCard = column.Cards[76];
        column.Cards.Move(76, 80);
        var expected = column.Cards.Select(card => card.Id).ToArray();
        Assert.True(await model.PersistCustomCardMoveAsync(new KanbanCardMoveRequest
        {
            TaskId = 77, SourceColumn = "Open", TargetColumn = "Open", NewIndex = 80,
            AfterTaskId = 81, BeforeTaskId = 82
        }));
        Assert.Equal(1, writes);
        Assert.Empty(refreshedCursors);
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.False(model.IsBoardAnchoredWindow);
        if (failure == "denied")
        {
            Assert.Empty(model.BoardColumns);
            Assert.Empty(model.Board.Tasks);
            Assert.Empty(model.TaskDetails);
            Assert.False(model.IsPaneOpen);
            Assert.False(model.HasPendingCardMove(77));
            return;
        }
        Assert.Same(column, Assert.Single(model.BoardColumns));
        Assert.Equal(17, column.ViewportTaskId);
        Assert.Equal(12, column.ViewportTaskOffset);
        Assert.Same(draft, model.CurrentTask);
        Assert.Equal("Unsaved full editor", draft.Title);
        Assert.Equal("Keep notes", draft.Description);
        Assert.Equal("Draft tag", Assert.Single(draft.Tags));
        Assert.Equal("Weekly", draft.RecurrenceKind);
        Assert.Single(draft.Steps);
        if (failReads)
        {
            Assert.Equal(expected, column.Cards.Select(card => card.Id));
            Assert.Same(originalCard, column.Cards[80]);
            Assert.True(model.HasPendingCardMove(77));
            Assert.True(model.HasBoardPagingError || column.HasPagingError);
            failReads = false;
            await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        }
        Assert.False(model.HasPendingCardMove(77));
        Assert.Equal(retainedRows, column.Cards.Count);
        Assert.Equal("77", column.Cards[80].Id);
        Assert.True(column.HasMore);
        Assert.Equal(1, writes);
        Assert.All(refreshedCursors, cursor => Assert.True(cursor is null || int.Parse(cursor) % 50 == 0));
    }

    private static KanbanApiException ThrottledRead() => new(HttpStatusCode.TooManyRequests, "Wait", "rate_limited", retryAfter: TimeSpan.Zero);

    [Theory]
    [InlineData("Open")]
    [InlineData("Review")]
    [InlineData(null)]
    public async Task CoherentRefreshAfterExternalMoveOrDeleteDoesNotResurrectSavedOverlay(string? externalCategory)
    {
        var saved = false;
        var writes = 0;
        var model = PagedBoardModel(method =>
        {
            Assert.Equal(nameof(IClientBoardTaskSession.MoveOwnedTaskAsync), method.Name);
            saved = true;
            writes++;
            return Task.FromResult(new MoveTaskResultDto { Task = new TaskDto { Id = 77, BoardId = 7, Category = "Done" },
                ClientMoveId = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]).ClientMoveId });
        }, columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>(
            [MoveColumn(1, "Open", saved ? externalCategory == "Open" ? 1 : 0 : 1),
             MoveColumn(2, "Done", 0), MoveColumn(3, "Review", saved && externalCategory == "Review" ? 1 : 0)],
            null, saved ? "v2" : "v1", 3)),
        taskRead: _ =>
        {
            var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
            var category = saved ? externalCategory : "Open";
            var contains = category is not null && query.ColumnGroup == category.ToUpperInvariant();
            return Task.FromResult(new PageDto<TaskSummaryDto>(contains ? [MoveSummary(category!)] : [], null, saved ? "v2" : "v1", contains ? 1 : 0));
        });
        await model.InitializeAsync();
        var source = model.BoardColumns[0];
        var target = model.BoardColumns[1];
        var card = Assert.Single(source.Cards);
        source.Cards.Remove(card);
        card.Category = "Done";
        target.Cards.Add(card);
        Assert.True(await model.PersistCustomCardMoveAsync(new KanbanCardMoveRequest
        {
            TaskId = 77, SourceColumn = "Open", TargetColumn = "Done", NewIndex = 0
        }));
        Assert.True(model.HasPendingCardMove(77));
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.False(model.HasPendingCardMove(77));
        Assert.Empty(target.Cards);
        var cards = model.BoardColumns.SelectMany(column => column.Cards).ToList();
        if (externalCategory is null) Assert.Empty(cards);
        else Assert.Equal(externalCategory, Assert.Single(cards).Category);
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.Empty(target.Cards);
        Assert.Equal(externalCategory is null ? 0 : 1, model.BoardColumns.Sum(column => column.Cards.Count));
        Assert.Equal(1, writes);
    }

    [Fact]
    public async Task OlderSavedRefreshCannotRetireNewerPendingAttemptForSameCard()
    {
        var targetRead = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var targetStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondPost = new TaskCompletionSource<MoveTaskResultDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var phase = 0;
        var writes = 0;
        var model = PagedBoardModel(method =>
        {
            Assert.Equal(nameof(IClientBoardTaskSession.MoveOwnedTaskAsync), method.Name);
            writes++;
            if (writes == 1)
            {
                phase = 1;
                return Task.FromResult(new MoveTaskResultDto { Task = new TaskDto { Id = 77, BoardId = 7, Category = "Done" },
                    ClientMoveId = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]).ClientMoveId });
            }
            secondStarted.SetResult();
            return secondPost.Task;
        }, columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>(
            [MoveColumn(1, "Open", phase == 0 ? 1 : 0), MoveColumn(2, "Done", phase == 1 ? 1 : 0),
             MoveColumn(3, "Review", phase == 2 ? 1 : 0)], null, $"v{phase + 1}", 3)),
        taskRead: _ =>
        {
            var group = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]).ColumnGroup;
            if (phase == 1 && group == "DONE")
            {
                targetStarted.TrySetResult();
                return targetRead.Task;
            }
            var category = phase == 0 ? "Open" : phase == 1 ? "Done" : "Review";
            return Task.FromResult(new PageDto<TaskSummaryDto>(group == category.ToUpperInvariant() ? [MoveSummary(category)] : [],
                null, $"v{phase + 1}", group == category.ToUpperInvariant() ? 1 : 0));
        });
        await model.InitializeAsync();
        var card = Assert.Single(model.BoardColumns[0].Cards);
        model.BoardColumns[0].Cards.Remove(card);
        model.BoardColumns[1].Cards.Add(card);
        var first = model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Open", TargetColumn = "Done" });
        Assert.True(await first);
        var firstRefresh = model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        await targetStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        model.BoardColumns[1].Cards.Remove(card);
        model.BoardColumns[2].Cards.Add(card);
        var second = model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Done", TargetColumn = "Review" });
        targetRead.SetResult(new([MoveSummary("Done")], null, "v2", 1));
        await firstRefresh;
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(model.HasPendingCardMove(77));
        Assert.Equal("Review", Assert.Single(model.BoardColumns.SelectMany(column => column.Cards)).Category);
        phase = 2;
        secondPost.SetResult(new() { Task = new TaskDto { Id = 77, BoardId = 7, Category = "Review" } });
        Assert.True(await second);
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.False(model.HasPendingCardMove(77));
        Assert.Equal("Review", Assert.Single(model.BoardColumns.SelectMany(column => column.Cards)).Category);
        Assert.Equal(2, writes);
    }

    [Theory]
    [InlineData(409, 409, 300, false)]
    [InlineData(400, 409, 300, false)]
    [InlineData(409, 400, 300, false)]
    [InlineData(400, 400, 300, false)]
    [InlineData(400, 409, 200, false)]
    [InlineData(409, 400, 200, false)]
    [InlineData(400, 409, 300, true)]
    [InlineData(409, 400, 300, true)]
    public void SimultaneousContinuationFailuresRecoverVisibleWindowsWithOneCombinedBudget(int initialStatus, int secondStatus, int retainedRows, bool newGesture) => RunBoardUiTest(async () =>
    {
        var proof = new TaskCompletionSource<PageDto<BoardColumnSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var proofStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recoveredAgain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var phase = 0;
        var catalogReads = 0;
        var prematureReads = 0;
        var proofReleased = false;
        var staleOpen = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var staleDone = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var appendReads = 0;
        var issuedCursors = new List<(string Group, string? Cursor)>();
        var model = PagedBoardModel(columnRead: _ =>
        {
            catalogReads++;
            if (catalogReads == 2)
            {
                proofStarted.SetResult();
                return proof.Task;
            }
            return Task.FromResult(Catalog());
        }, taskRead: _ =>
        {
            var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
            var request = Assert.IsType<PageRequest>(TestProxy.CurrentArguments[2]);
            issuedCursors.Add((query.ColumnGroup!, request.Cursor));
            var baseId = query.ColumnGroup == "OPEN" ? 0 : 10000;
            var offset = request.Cursor is not null ? int.Parse(request.Cursor.Split(':')[1])
                : query.AnchorTaskId is { } anchor ? anchor - baseId - 1 : 0;
            if (phase == 1 && offset == retainedRows)
            {
                appendReads++;
                return query.ColumnGroup == "OPEN" ? staleOpen.Task : staleDone.Task;
            }
            if (phase == 2 && request.Cursor is not null)
                return Task.FromException<PageDto<TaskSummaryDto>>(ContinuationFailure(secondStatus));
            if (phase == 1 && !proofReleased) prematureReads++;
            var rows = Enumerable.Range(baseId + offset + 1, request.PageSize)
                .Select(id => MoveSummary(query.ColumnGroup == "OPEN" ? "Open" : "Done") with { Id = id, Title = $"v{phase + 1} card {id}" }).ToArray();
            return Task.FromResult(new PageDto<TaskSummaryDto>(rows, $"v{phase + 1}:{offset + rows.Length}", $"v{phase + 1}",
                request.Cursor is null ? 1000 : null, IsAnchoredWindow: query.AnchorTaskId.HasValue));
        });
        await model.InitializeAsync();
        foreach (var column in model.BoardColumns)
            while (column.Cards.Count < retainedRows) await column.LoadMoreCommand!.ExecuteAsync(null);
        var originals = model.BoardColumns.ToArray();
        originals[0].IsViewportAnchor = true;
        originals[0].ViewportTaskId = retainedRows - 33;
        originals[0].ViewportTaskOffset = 9;
        originals[1].ViewportTaskId = 10000 + retainedRows - 33;
        model.BoardTaskPages.Changed += (_, _) =>
        {
            if (model.BoardTaskPages.Columns.Count == 2 && model.BoardTaskPages.Columns.All(column => column.Tasks.CollectionVersion == "v2"))
                recovered.TrySetResult();
            if (model.BoardTaskPages.Columns.Count == 2 && model.BoardTaskPages.Columns.All(column => column.Tasks.CollectionVersion == "v3"))
                recoveredAgain.TrySetResult();
        };
        phase = 1;
        var oldReaders = model.BoardTaskPages.Columns.ToArray();
        var appends = Task.WhenAll(oldReaders.Select(column => column.Tasks.LoadMoreAsync()));
        Assert.Equal(2, appendReads);
        staleOpen.SetException(ContinuationFailure(initialStatus));
        staleDone.SetException(ContinuationFailure(initialStatus));
        BoardTestUiContext.SetPhase("initial continuation failures");
        await appends;
        BoardTestUiContext.SetPhase("fresh catalog proof started");
        await proofStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, catalogReads);
        Assert.Equal(0, prematureReads);
        Assert.All(originals, column => Assert.Equal(retainedRows, column.Cards.Count));
        proofReleased = true;
        proof.SetResult(Catalog());
        BoardTestUiContext.SetPhase("recovered collection publication");
        await recovered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        BoardTestUiContext.SetPhase("automatic recovery settlement");
        await WaitForAutomaticBoardRecoveryAsync(model);
        Assert.Equal(2, catalogReads);
        Assert.All(model.BoardColumns, column => Assert.Equal(50, column.Cards.Count));
        Assert.Same(originals[0], model.BoardColumns[0]);
        Assert.Equal(retainedRows - 33, originals[0].ViewportTaskId);
        Assert.Equal(9, originals[0].ViewportTaskOffset);
        Assert.True(originals[0].IsViewportRestorePending);
        Assert.False(model.IsBoardAnchoredWindow);
        await Task.Yield();
        phase = 2;
        if (newGesture)
        {
            await model.BoardColumns[0].LoadMoreCommand!.ExecuteAsync(true);
            await recoveredAgain.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await WaitForAutomaticBoardRecoveryAsync(model);
            Assert.Equal(3, catalogReads);
            Assert.All(model.BoardColumns, column => Assert.Equal(50, column.Cards.Count));
            Assert.All(model.BoardTaskPages.Columns, column => Assert.False(column.Tasks.HasError));
            Assert.Equal(retainedRows - 33, originals[0].ViewportTaskId);
            Assert.Equal(9, originals[0].ViewportTaskOffset);
            return;
        }
        BoardTestUiContext.SetPhase("second continuation failures");
        await Task.WhenAll(model.BoardTaskPages.Columns.Select(column => column.Tasks.LoadMoreAsync()));
        Assert.Equal(2, catalogReads);
        Assert.All(model.BoardColumns, column => Assert.Equal(50, column.Cards.Count));
        Assert.All(model.BoardTaskPages.Columns, column => Assert.True(column.Tasks.RequiresRefresh));
        await model.BoardColumns[0].LoadMoreCommand!.ExecuteAsync(true);
        Assert.Equal(2, catalogReads);
        BoardTestUiContext.SetPhase("explicit catalog refresh");
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.Equal(3, catalogReads);
        Assert.All(model.BoardColumns, column => Assert.Equal(50, column.Cards.Count));
        Assert.All(model.BoardTaskPages.Columns, column => Assert.Equal("v3", column.Tasks.CollectionVersion));
        foreach (var group in new[] { "OPEN", "DONE" })
        {
            Assert.Single(issuedCursors, request => request.Group == group && request.Cursor == $"v1:{retainedRows}");
            Assert.Single(issuedCursors, request => request.Group == group && request.Cursor == $"v2:{retainedRows + 8}");
        }

        PageDto<BoardColumnSummaryDto> Catalog() => new([MoveColumn(1, "Open", 1000), MoveColumn(2, "Done", 1000)], null, $"v{phase + 1}", 2);
        static KanbanApiException ContinuationFailure(int status) => new((HttpStatusCode)status, "Invalid continuation",
            status == 400 ? "paging_cursor_invalid" : "paging_collection_changed");
    });

    [Theory]
    [InlineData(400)]
    [InlineData(409)]
    public void OwnerReplacementDuringAutomaticCatalogRecoveryCannotPublishOldPrefix(int status) => RunBoardUiTest(async () =>
    {
        var proof = new TaskCompletionSource<PageDto<BoardColumnSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var changed = false;
        var model = PagedBoardModel(columnRead: _ =>
        {
            if (changed)
            {
                started.TrySetResult();
                return proof.Task;
            }
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", 1000)], null, "v1", 1));
        }, taskRead: _ =>
        {
            if (changed) return Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException((HttpStatusCode)status,
                "Changed", status == 400 ? "paging_cursor_invalid" : "paging_collection_changed"));
            return Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Open")], "more", "v1", 1000));
        });
        await model.InitializeAsync();
        changed = true;
        await model.BoardTaskPages.Columns[0].Tasks.LoadMoreAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var replacement = CreateProxy<ICompleteBoardPages>(method => method.Name switch
        {
            nameof(IClientBoardTaskSession.SupportsBoardTaskPagesAsync) => Task.FromResult(true),
            nameof(IClientBoardTaskSession.ReadEditorConfigurationAsync) => Task.FromResult(new BoardEditorConfiguration([], [])),
            nameof(IClientBoardTaskPageReader.ReadBoardColumnsPageAsync) => Task.FromResult(new PageDto<BoardColumnSummaryDto>(
                [MoveColumn(9, "Replacement", 1)], null, "new-owner", 1)),
            nameof(IClientTaskPageReader.ReadTasksPageAsync) => Task.FromResult(new PageDto<TaskSummaryDto>(
                [MoveSummary("Replacement") with { Id = 999 }], null, "new-owner", 1)),
            _ => throw new InvalidOperationException(method.Name)
        });
        model.CancelPagedReads();
        model.ConfigureCloudPaging(replacement, 11, new(8, 2), () => true, action => action());
        await model.InitializeAsync();
        proof.SetResult(new([MoveColumn(1, "Open", 1000)], null, "v2", 1));
        await WaitForAutomaticBoardRecoveryAsync(model);
        Assert.Equal("Replacement", Assert.Single(model.BoardColumns).Name);
        Assert.Equal("999", Assert.Single(model.BoardColumns[0].Cards).Id);
        Assert.Equal("new-owner", model.BoardTaskPages.Catalog.CollectionVersion);
        Assert.False(model.HasBoardPagingError);
    });

    [Theory]
    [InlineData(200)]
    [InlineData(300)]
    public void DeniedFreshProofAfterExpiredContinuationClearsProtectedRetainedPrefix(int retainedRows) => RunBoardUiTest(async () =>
    {
        var proof = new TaskCompletionSource<PageDto<BoardColumnSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var denied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var expired = false;
        var catalogReads = 0;
        var model = PagedBoardModel(columnRead: _ =>
        {
            catalogReads++;
            if (expired)
            {
                started.TrySetResult();
                return proof.Task;
            }
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", 1000)], null, "v1", 1));
        }, taskRead: _ =>
        {
            var request = Assert.IsType<PageRequest>(TestProxy.CurrentArguments![2]);
            if (expired)
            {
                Assert.NotNull(request.Cursor);
                return Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException(HttpStatusCode.BadRequest,
                    "Expired", "paging_cursor_invalid"));
            }
            var offset = request.Cursor is null ? 0 : int.Parse(request.Cursor);
            return Task.FromResult(new PageDto<TaskSummaryDto>(Enumerable.Range(offset + 1, request.PageSize)
                .Select(id => MoveSummary("Open") with { Id = id }).ToArray(), (offset + request.PageSize).ToString(), "v1", 1000));
        });
        await model.InitializeAsync();
        var column = Assert.Single(model.BoardColumns);
        while (column.Cards.Count < retainedRows) await column.LoadMoreCommand!.ExecuteAsync(null);
        column.ViewportTaskId = retainedRows - 20;
        model.BoardTaskPages.Changed += (_, _) =>
        {
            if (model.BoardTaskPages.IsAccessDenied) denied.TrySetResult();
        };
        expired = true;
        await model.BoardTaskPages.Columns[0].Tasks.LoadMoreAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(retainedRows, column.Cards.Count);
        proof.SetException(new KanbanApiException(HttpStatusCode.Forbidden, "Denied", "forbidden"));
        await denied.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitForAutomaticBoardRecoveryAsync(model);
        Assert.Empty(model.BoardColumns);
        Assert.Empty(model.Board.Tasks);
        Assert.Empty(model.TaskDetails);
        Assert.False(model.IsPaneOpen);
        Assert.Equal(2, catalogReads);
    });

    private static void RunBoardUiTest(Func<Task> test)
    {
        var previous = SynchronizationContext.Current;
        using var context = new BoardTestUiContext(test.Method.Name);
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var operation = test();
            while (!operation.IsCompleted) context.RunNext();
            operation.GetAwaiter().GetResult();
        }
        catch
        {
            // Preserve the original assertion/timeout. Its outstanding async
            // continuations must not crash the entire test host during teardown.
            context.AbandonFailedOperation();
            throw;
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    [Fact]
    public void FailedUiPumpDoesNotTurnItsLateContinuationIntoATestHostCrash()
    {
        var context = new BoardTestUiContext(nameof(FailedUiPumpDoesNotTurnItsLateContinuationIntoATestHostCrash));
        context.AbandonFailedOperation();
        context.Dispose();
        var invoked = false;
        context.Post(_ => invoked = true, null);
        Assert.False(invoked);
    }

    private static async Task WaitForAutomaticBoardRecoveryAsync(KanbanTasker.Presentation.ViewModels.BoardViewModel model)
    {
        var field = typeof(KanbanTasker.Presentation.ViewModels.BoardViewModel).GetField("_automaticTaskPageRecoveryAttempt",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (field.GetValue(model) is not null)
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, "Automatic owned recovery did not settle.");
            await Task.Delay(1);
        }
    }

    // Presentation collections are UI-thread owned; pump that boundary instead of
    // publishing parallel Task.Yield continuations into a thread-pool-only fake UI.
    private sealed class BoardTestUiContext(string testName) : SynchronizationContext, IDisposable
    {
        private readonly object _gate = new();
        private bool _failed;
        private string _phase = "test initialization";
        private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback Callback, object? State)> _callbacks = new();
        public static void SetPhase(string phase)
        {
            if (Current is BoardTestUiContext context) context._phase = phase;
        }
        public void AbandonFailedOperation() { lock (_gate) _failed = true; }
        public override void Post(SendOrPostCallback callback, object? state)
        {
            lock (_gate)
            {
                if (_failed) return;
                try { _callbacks.Add((callback, state)); }
                catch (ObjectDisposedException exception) { throw new InvalidOperationException($"Late callback after successful fake UI teardown: {testName}", exception); }
            }
        }
        public void RunNext()
        {
            var arrived = _callbacks.TryTake(out var work, TimeSpan.FromSeconds(5));
            ThreadPool.GetAvailableThreads(out var workers, out var io);
            Assert.True(arrived, $"The owned UI recovery did not complete. Phase={_phase}; available workers={workers}; IO={io}; pending work={ThreadPool.PendingWorkItemCount}.");
            work.Callback(work.State);
        }
        public void Dispose() { lock (_gate) _callbacks.Dispose(); }
    }
}
