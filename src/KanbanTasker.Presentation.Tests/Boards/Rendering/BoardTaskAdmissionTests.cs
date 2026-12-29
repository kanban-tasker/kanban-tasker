using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Fact]
    public async Task MeasuredFiveColumnViewportLoadsBeyondBootstrapWithoutReadingOffscreenColumns()
    {
        var reads = new List<int>();
        var model = PagedBoardModel(effective: true,
            columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>(
                Enumerable.Range(1, 8).Select(id => AdmissionHeader(id, 1)).ToArray(), null, "v1", 8)),
            taskRead: _ =>
            {
                var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
                var id = query.EffectiveColumnId!.Value;
                reads.Add(id);
                return Task.FromResult(new PageDto<TaskSummaryDto>(
                    [MoveSummary($"Column {id}") with { Id = id * 10000 + 1 }], null, "v1", 1));
            });
        await model.InitializeAsync();
        Assert.Equal(new[] { 1, 2, 3 }, reads.Order());

        foreach (var column in model.BoardColumns)
        {
            column.SetTaskReadAdmission(column.Id <= 5);
            if (column.IsTaskReadAdmitted && column.Cards.Count == 0)
                await column.LoadMoreCommand!.ExecuteAsync(null);
        }

        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, reads.Order());
        Assert.All(model.BoardColumns.Take(5), column => Assert.Single(column.Cards));
        Assert.All(model.BoardColumns.Skip(5), column => Assert.Empty(column.Cards));
    }

    [Fact]
    public async Task PendingCrossColumnMoveProtectsItsSourceAndDestinationNotEveryVisitedWindow()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = new TaskCompletionSource<MoveTaskResultDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = 0;
        var model = PagedBoardModel(effective: true,
            mutation: _ =>
            {
                writes++;
                entered.SetResult();
                return result.Task;
            },
            columnRead: _ =>
            {
                var page = Assert.IsType<PageRequest>(TestProxy.CurrentArguments![3]);
                var anchor = (int?)TestProxy.CurrentArguments[4];
                var start = anchor ?? 1;
                return Task.FromResult(new PageDto<BoardColumnSummaryDto>(Enumerable.Range(start, Math.Min(page.PageSize, 21 - start))
                    .Select(id => AdmissionHeader(id, 1)).ToArray(), null, "v1", 20, IsAnchoredWindow: anchor is not null));
            },
            taskRead: _ =>
            {
                var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
                var id = query.EffectiveColumnId!.Value;
                return Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary($"Column {id}") with { Id = id * 10000 + 1 }], null, "v1", 1));
            });
        await model.InitializeAsync();
        foreach (var column in model.BoardColumns) column.SetTaskReadAdmission(false);
        var moving = model.PersistCustomCardMoveAsync(new()
        {
            TaskId = 10001, SourceColumnId = 1, TargetColumnId = 2,
            SourceColumn = "Column 1", TargetColumn = "Column 2", BeforeTaskId = 20001, NewIndex = 0
        });
        await Task.WhenAny(moving, entered.Task);
        Assert.False(moving.IsCompleted, model.LoadErrorMessage);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        foreach (var column in model.BoardColumns.Skip(2).ToArray())
        {
            column.SetTaskReadAdmission(true);
            if (column.Cards.Count == 0) await column.LoadMoreCommand!.ExecuteAsync(null);
            column.SetTaskReadAdmission(false);
        }
        Assert.True(model.HasPendingCardMove(10001));
        Assert.NotEmpty(model.BoardTaskPages.Columns[0].Tasks.Items);
        Assert.NotEmpty(model.BoardTaskPages.Columns[1].Tasks.Items);
        Assert.Empty(model.BoardTaskPages.Columns[2].Tasks.Items);
        Assert.Equal(8, model.BoardTaskPages.WarmTaskWindowCount);
        Assert.Equal(0, model.BoardTaskPages.ProtectedTaskWindowOverflow);
        Assert.Equal(1, writes);
        // Complete this test-owned write as a definite failure; cache recovery must never replay it.
        result.SetException(new KanbanApiException(HttpStatusCode.BadRequest, "Rejected", "move_rejected"));
        Assert.False(await moving);
        Assert.Equal(1, writes);
    }

    [Fact]
    public async Task HorizontalWarmCacheReleasesRowsButPreservesPixelBookmarkDraftAndInteractionPins()
    {
        var reads = new List<(int Column, int? Anchor)>();
        var model = PagedBoardModel(effective: true,
            columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>(Enumerable.Range(1, 20)
                .Select(id => AdmissionHeader(id, 1000)).ToArray(), null, "v1", 20)),
            taskRead: _ =>
            {
                var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
                var page = Assert.IsType<PageRequest>(TestProxy.CurrentArguments[2]);
                var id = query.EffectiveColumnId!.Value;
                reads.Add((id, query.AnchorTaskId));
                var offset = page.Cursor is null ? (query.AnchorTaskId ?? id * 10000 + 1) - id * 10000 - 1 : int.Parse(page.Cursor);
                return Task.FromResult(new PageDto<TaskSummaryDto>(Enumerable.Range(id * 10000 + offset + 1, 50)
                    .Select(taskId => MoveSummary($"Column {id}") with { Id = taskId, PositionKey = taskId * 1024L }).ToArray(),
                    (offset + 50).ToString(), "v1", 1000, IsAnchoredWindow: query.AnchorTaskId is not null));
            });
        await model.InitializeAsync();
        model.NewTask("Column 1");
        var draft = model.CurrentTask;
        draft.Title = "Unsubmitted independent draft";
        foreach (var column in model.BoardColumns) column.SetTaskReadAdmission(false);
        foreach (var column in model.BoardColumns.ToArray())
        {
            column.SetTaskReadAdmission(true);
            while (column.Cards.Count < 300) await column.LoadMoreCommand!.ExecuteAsync(null);
            column.ViewportTaskId = column.Id * 10000 + 201;
            column.ViewportTaskOffset = 7;
            column.SetTaskReadAdmission(false);
            if (column.Id == 2) column.IsKeyboardFocusPinned = true;
            if (column.Id == 3) column.IsDragPinned = true;
            Assert.True(model.BoardTaskPages.RetainedTaskCount <= 2400);
            Assert.True(model.Board.Tasks.Count <= 2400);
        }
        var first = model.BoardColumns[0];
        Assert.Empty(first.Cards);
        Assert.NotEmpty(model.BoardColumns[1].Cards);
        Assert.NotEmpty(model.BoardColumns[2].Cards);
        Assert.Same(draft, model.CurrentTask);
        Assert.Equal("Unsubmitted independent draft", model.CurrentTask.Title);
        Assert.True(model.IsPaneOpen);
        Assert.Equal(10201, first.ViewportTaskId);
        Assert.Equal(7, first.ViewportTaskOffset);
        reads.Clear();
        first.SetTaskReadAdmission(true);
        await first.LoadMoreCommand!.ExecuteAsync(null);
        Assert.Equal((1, (int?)10201), Assert.Single(reads));
        Assert.Equal("10201", first.Cards[0].Id);
        Assert.Equal(7, first.ViewportTaskOffset);
        Assert.True(first.IsViewportRestorePending);
        Assert.Same(draft, model.CurrentTask);
    }

    [Fact]
    public async Task OneThousandAuthoritativelyEmptyHeadersNeedNoTaskReads()
    {
        var reads = 0;
        var model = PagedBoardModel(effective: true, columnRead: _ =>
        {
            var request = Assert.IsType<PageRequest>(TestProxy.CurrentArguments![3]);
            var offset = request.Cursor is null ? 0 : int.Parse(request.Cursor);
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>(Enumerable.Range(offset + 1, 50)
                .Select(id => AdmissionHeader(id, 0)).ToArray(), offset < 950 ? (offset + 50).ToString() : null,
                "v1", 1000) { BoardColumnCounts = new(0) });
        }, taskRead: _ =>
        {
            reads++;
            throw new InvalidOperationException("A fresh zero count is already an authorized empty projection.");
        });
        await model.InitializeAsync();
        for (var batch = 0; batch < 20; batch++)
        {
            foreach (var state in model.BoardTaskPages.Columns)
                await state.Tasks.LoadMoreAsync();
            Assert.All(model.BoardTaskPages.Columns, state => Assert.True(state.Tasks.IsComplete));
            Assert.True(model.BoardColumns.Count <= 100);
            if (batch < 19) await model.LoadMoreBoardColumnsCommand.ExecuteAsync(null);
        }
        Assert.Equal(0, reads);
        Assert.Equal(1000, model.BoardTaskPages.Catalog.TotalCount);
    }

    [Fact]
    public async Task MeasuredRefreshReadsOnlyVisibleAndPinnedColumnsAndReturnsAtLatestDeepBookmark()
    {
        var reads = new List<(int Column, int? Anchor, string? Cursor)>();
        var version = "v1";
        var held = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holdReturn = false;
        var model = PagedBoardModel(effective: true,
            columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>(Enumerable.Range(1, 50)
                .Select(id => AdmissionHeader(id, 1000)).ToArray(), null, version, 50)),
            taskRead: _ =>
            {
                var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
                var page = Assert.IsType<PageRequest>(TestProxy.CurrentArguments[2]);
                var column = query.EffectiveColumnId!.Value;
                reads.Add((column, query.AnchorTaskId, page.Cursor));
                var offset = query.BeforeTaskId is { } before ? Math.Max(0, before - column * 10000 - 51)
                    : page.Cursor is null ? (query.AnchorTaskId ?? column * 10000 + 1) - column * 10000 - 1 : int.Parse(page.Cursor);
                var rows = Enumerable.Range(column * 10000 + offset + 1, Math.Min(50, 1000 - offset))
                    .Select(id => MoveSummary($"Column {column}") with { Id = id, PositionKey = id * 1024L }).ToArray();
                var response = new PageDto<TaskSummaryDto>(rows, offset + rows.Length < 1000 ? (offset + rows.Length).ToString() : null,
                    version, 1000, IsAnchoredWindow: query.AnchorTaskId is not null || query.BeforeTaskId is not null);
                if (holdReturn && column == 25)
                {
                    holdReturn = false;
                    entered.SetResult();
                    return held.Task;
                }
                return Task.FromResult(response);
            });
        await model.InitializeAsync();
        foreach (var column in model.BoardColumns)
        {
            column.SetTaskReadAdmission(true);
            if (column.Cards.Count == 0) await column.LoadMoreCommand!.ExecuteAsync(null);
            column.ViewportTaskId = column.Id * 10000 + 1;
            column.SetTaskReadAdmission(false);
        }
        var deep = model.BoardColumns[24];
        deep.SetTaskReadAdmission(true);
        while (deep.Cards.Count < 300) await deep.LoadMoreCommand!.ExecuteAsync(null);
        deep.ViewportTaskId = 250250;
        deep.ViewportTaskOffset = 7;
        deep.SetTaskReadAdmission(false);
        model.BoardColumns[9].SetTaskReadAdmission(true);
        model.BoardColumns[19].IsKeyboardFocusPinned = true;
        reads.Clear();
        version = "v2";
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.Equal(new[] { 10, 20 }, reads.Select(read => read.Column).Order());
        Assert.Empty(deep.Cards);
        Assert.False(deep.IsTaskWindowCurrent);
        Assert.Equal(7, deep.ViewportTaskOffset);
        deep.ViewportTaskId = 250260;
        reads.Clear();
        deep.SetTaskReadAdmission(true);
        await deep.LoadMoreCommand!.ExecuteAsync(null);
        Assert.Equal((25, (int?)250260, (string?)null), Assert.Single(reads));
        Assert.Equal("250260", deep.Cards[0].Id);
        Assert.Equal(50, deep.Cards.Count);
        Assert.True(deep.IsTaskWindowCurrent);
        Assert.Equal(7, deep.ViewportTaskOffset);
        deep.SetTaskReadAdmission(false);
        version = "v3";
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.Equal(250260, deep.ViewportTaskId);
        Assert.Equal(7, deep.ViewportTaskOffset);
        Assert.Empty(deep.Cards);
        reads.Clear();
        holdReturn = true;
        deep.SetTaskReadAdmission(true);
        var returning = deep.LoadMoreCommand!.ExecuteAsync(null);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        deep.ViewportTaskId = 250400;
        deep.ViewportTaskOffset = 13;
        held.SetResult(new(Enumerable.Range(250260, 50).Select(id => MoveSummary("Column 25") with { Id = id }).ToArray(),
            "309", "v3", 1000, IsAnchoredWindow: true));
        await returning;
        Assert.Equal(new int?[] { 250260, 250400 }, reads.Select(read => read.Anchor));
        Assert.Equal("250400", deep.Cards[0].Id);
        Assert.Equal(13, deep.ViewportTaskOffset);
        Assert.True(deep.IsTaskWindowCurrent);
        for (var page = 0; deep.HasMore && page < 25; page++)
        {
            deep.ViewportTaskId = int.Parse(deep.Cards[^1].Id);
            await deep.LoadMoreCommand!.ExecuteAsync(null);
            Assert.True(deep.Cards.Count <= 300);
        }
        Assert.Equal("251000", deep.Cards[^1].Id);
        for (var page = 0; deep.LoadPreviousCommand!.CanExecute(null) && page < 25; page++)
        {
            deep.ViewportTaskId = int.Parse(deep.Cards[0].Id);
            await deep.LoadPreviousCommand.ExecuteAsync(null);
            Assert.True(deep.Cards.Count <= 300);
        }
        Assert.Equal("250001", deep.Cards[0].Id);
        model.BoardColumns[19].IsKeyboardFocusPinned = false;
        reads.Clear();
        await model.ShowFirstBoardColumnsCommand.ExecuteAsync(null);
        Assert.Equal(new[] { 1, 2, 3 }, reads.Select(read => read.Column));
        Assert.All(reads, read => Assert.Null(read.Anchor));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public async Task MalformedOrExplicitlyUnprovenEmptyHeaderCannotInventTaskAuthority(long count)
    {
        var reads = 0;
        var reader = CreateProxy<IEffectiveCompleteBoardPages>(method => method.Name switch
        {
            nameof(IClientEffectiveBoardPageReader.ReadEffectiveBoardColumnsPageAsync) => Task.FromResult(
                new PageDto<BoardColumnSummaryDto>([AdmissionHeader(1, count)], null, "v1", 1)),
            nameof(IClientTaskPageReader.ReadTasksPageAsync) => ReadTasks(),
            _ => throw new InvalidOperationException(method.Name)
        });
        Task<PageDto<TaskSummaryDto>> ReadTasks()
        {
            reads++;
            return Task.FromResult(new PageDto<TaskSummaryDto>([], null, "v1", 0));
        }
        using var state = new BoardTaskPageCollection();
        state.Reset(reader, 11, 7, new() { BoardId = 7 }, new(7, 1), () => true,
            allowEmptyHeaderProof: _ => false);
        await state.LoadColumnsAsync();
        if (count < 0)
        {
            Assert.True(state.Catalog.HasError);
            Assert.Empty(state.Columns);
            Assert.Equal(0, reads);
        }
        else
        {
            await Assert.Single(state.Columns).Tasks.LoadMoreAsync();
            Assert.Equal(1, reads);
        }
    }

    private static BoardColumnSummaryDto AdmissionHeader(int id, long count) =>
        new(id, 7, $"Column {id}", "", id, 0, 300, "", false, false, false, count)
        { DefaultCategory = "Column 1", FirstConfiguredColumnId = 1 };

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task DeferredPublicationRequiresLatestEditorPinAndCurrentOwner(bool replaceOwner, bool nearbyPin)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var owner = true;
        var reads = 0;
        BoardTaskWindowBookmark bookmark = new(77, new HashSet<int>());
        var reader = CreateProxy<IEffectiveCompleteBoardPages>(method => method.Name switch
        {
            nameof(IClientEffectiveBoardPageReader.ReadEffectiveBoardColumnsPageAsync) => Task.FromResult(
                new PageDto<BoardColumnSummaryDto>([AdmissionHeader(1, 1000)], null, "v1", 1)),
            nameof(IClientTaskPageReader.ReadTasksPageAsync) => HeldRead(),
            _ => throw new InvalidOperationException(method.Name)
        });
        Task<PageDto<TaskSummaryDto>> HeldRead()
        {
            reads++;
            entered.SetResult();
            return response.Task;
        }
        using var state = new BoardTaskPageCollection();
        state.Reset(reader, 11, 7, new() { BoardId = 7 }, new(7, 1), () => owner,
            taskBookmark: _ => bookmark, deferredTaskColumns: new HashSet<string> { "1:" });
        await state.LoadColumnsAsync();
        var window = Assert.Single(state.Columns).Tasks;
        var loading = window.LoadMoreAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        bookmark = new(77, new HashSet<int> { nearbyPin ? 88 : 500 });
        if (replaceOwner) owner = false;
        response.SetResult(new(Enumerable.Range(77, 50).Select(id => MoveSummary("Column 1") with { Id = id }).ToArray(),
            "more", "v1", 1000, IsAnchoredWindow: true));
        await loading;
        if (nearbyPin)
        {
            Assert.Contains(window.Items, row => row.Id == 88);
            Assert.Equal("v1", window.CollectionVersion);
            Assert.False(window.HasError);
        }
        else
        {
            Assert.Empty(window.Items);
            Assert.Null(window.CollectionVersion);
            Assert.Equal(!replaceOwner, window.HasError);
        }
        Assert.Equal(1, reads);
    }

    [Theory]
    [InlineData(503)]
    [InlineData(403)]
    public async Task FailedFreshSourceCannotDispatchMoveWhileTransientRowsRemainVisible(int status)
    {
        var failed = false;
        var writes = 0;
        var model = PagedBoardModel(effective: true,
            mutation: _ => { writes++; return Task.FromResult(new MoveTaskResultDto()); },
            columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>([AdmissionHeader(1, 1)],
                null, failed ? "v2" : "v1", 1)),
            taskRead: _ => failed
                ? Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException((HttpStatusCode)status, "Read failed", "read_failed"))
                : Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Column 1")], null, "v1", 1)));
        await model.InitializeAsync();
        var column = Assert.Single(model.BoardColumns);
        column.SetTaskReadAdmission(true);
        failed = true;
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.False(await model.PersistCustomCardMoveAsync(new()
        {
            TaskId = 77, SourceColumnId = 1, TargetColumnId = 1,
            SourceColumn = "Column 1", TargetColumn = "Column 1"
        }));
        Assert.Equal(0, writes);
        if (status == 503)
        {
            Assert.Single(column.Cards);
            Assert.False(column.IsTaskWindowCurrent);
            Assert.True(column.HasPagingError);
        }
        else Assert.Empty(model.BoardColumns);
    }

    [Fact]
    public async Task CommittedMoveIsNotReclassifiedWhenConcurrentFreshReadLosesSourceAuthority()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<MoveTaskResultDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshed = false;
        var writes = 0;
        string? moveId = null;
        var model = PagedBoardModel(effective: true, mutation: method =>
        {
            Assert.Equal(nameof(IClientBoardTaskSession.MoveOwnedTaskAsync), method.Name);
            writes++;
            moveId = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]).ClientMoveId;
            entered.SetResult();
            return response.Task;
        }, columnRead: _ =>
        {
            var anchor = (int?)TestProxy.CurrentArguments![4];
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>([AdmissionHeader(1, refreshed ? 0 : 1)], null,
                refreshed ? "v2" : "v1", 1, IsAnchoredWindow: anchor is not null));
        }, taskRead: _ => refreshed
            ? Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Wait", "unavailable"))
            : Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Column 1")], null, "v1", 1)));
        await model.InitializeAsync();
        model.BoardColumns[0].SetTaskReadAdmission(true);
        var move = model.PersistCustomCardMoveAsync(new()
        {
            TaskId = 77, SourceColumnId = 1, TargetColumnId = 1,
            SourceColumn = "Column 1", TargetColumn = "Column 1"
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        refreshed = true;
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        response.SetResult(new() { Task = new() { Id = 77, BoardId = 7, Category = "Column 1" }, ClientMoveId = moveId! });
        Assert.True(await move);
        Assert.Equal(1, writes);
        Assert.True(model.HasPendingCardMove(77));
    }

    [Fact]
    public async Task TwoAcknowledgedMovesKeepCurrentSourceWithoutRestampingReceiptRevision()
    {
        var revision = 1;
        var writes = 0;
        var model = PagedBoardModel(effective: true, mutation: method =>
        {
            Assert.Equal(nameof(IClientBoardTaskSession.MoveOwnedTaskAsync), method.Name);
            var request = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
            Assert.Equal($"v{revision}", request.CollectionVersion);
            writes++;
            revision++;
            return Task.FromResult(new MoveTaskResultDto
            {
                Task = new() { Id = 77, BoardId = 7, Category = "Column 1", PositionKey = writes * 1024 },
                ClientMoveId = request.ClientMoveId
            });
        }, columnRead: _ =>
        {
            var anchor = (int?)TestProxy.CurrentArguments![4];
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>([AdmissionHeader(1, 1)], null,
                $"v{revision}", 1, IsAnchoredWindow: anchor is not null));
        }, taskRead: _ => Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Column 1")], null, $"v{revision}", 1)));
        await model.InitializeAsync();
        var request = new KanbanCardMoveRequest
        {
            TaskId = 77, SourceColumnId = 1, TargetColumnId = 1,
            SourceColumn = "Column 1", TargetColumn = "Column 1"
        };
        Assert.True(await model.PersistCustomCardMoveAsync(request));
        Assert.True(await model.PersistCustomCardMoveAsync(request));
        Assert.Equal(2, writes);
        Assert.True(model.BoardColumns[0].IsTaskWindowCurrent);
        Assert.Equal("v1", model.BoardTaskPages.Catalog.CollectionVersion);
    }

    [Theory]
    [InlineData("neighbor")]
    [InlineData("denied")]
    [InlineData("unconfirmed")]
    [InlineData("owner-replaced")]
    [InlineData("empty")]
    [InlineData("neighbor-missing")]
    public async Task DeletedDeferredBookmarkNeedsIndependentHeaderAuthorityAndAtMostOneNeighborRetry(string outcome)
    {
        var deleted = false;
        var current = true;
        var taskReads = new List<int?>();
        var headerProofs = 0;
        var model = PagedBoardModel(effective: true, isOwnerCurrent: () => current, columnRead: _ =>
        {
            var request = Assert.IsType<PageRequest>(TestProxy.CurrentArguments![3]);
            var anchor = (int?)TestProxy.CurrentArguments[4];
            if (request.PageSize == 1)
            {
                headerProofs++;
                Assert.Equal(4, anchor);
                if (outcome is "denied" or "unconfirmed")
                    return Task.FromException<PageDto<BoardColumnSummaryDto>>(new KanbanApiException(
                        outcome == "denied" ? HttpStatusCode.NotFound : HttpStatusCode.ServiceUnavailable,
                        "Authority proof failed", "paging_resource_not_found"));
                if (outcome == "owner-replaced") current = false;
                return Task.FromResult(new PageDto<BoardColumnSummaryDto>([AdmissionHeader(4, outcome == "empty" ? 0 : 999)],
                    null, "v2", 4, IsAnchoredWindow: true));
            }
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>(Enumerable.Range(1, 4)
                .Select(id => AdmissionHeader(id, deleted && id == 4 ? outcome == "empty" ? 0 : 999 : 1000)).ToArray(),
                null, deleted ? "v2" : "v1", 4));
        }, taskRead: _ =>
        {
            var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
            var page = Assert.IsType<PageRequest>(TestProxy.CurrentArguments[2]);
            var id = query.EffectiveColumnId!.Value;
            taskReads.Add(query.AnchorTaskId);
            if (deleted && (query.AnchorTaskId == 40250 || outcome == "neighbor-missing" && query.AnchorTaskId == 40251))
                return Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException(HttpStatusCode.NotFound,
                    "Missing anchor or collection", "paging_resource_not_found"));
            var start = page.Cursor is null ? query.AnchorTaskId ?? id * 10000 + 1 : int.Parse(page.Cursor);
            var rows = Enumerable.Range(start, 50).Select(taskId => MoveSummary($"Column {id}") with { Id = taskId }).ToArray();
            return Task.FromResult(new PageDto<TaskSummaryDto>(rows, (start + 50).ToString(), deleted ? "v2" : "v1",
                deleted && id == 4 ? 999 : 1000, IsAnchoredWindow: query.AnchorTaskId is not null));
        });
        await model.InitializeAsync();
        var deep = model.BoardColumns[3];
        while (deep.Cards.Count < 300) await deep.LoadMoreCommand!.ExecuteAsync(null);
        deep.ViewportTaskId = 40250;
        deep.ViewportTaskOffset = 7;
        deleted = true;
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.Empty(deep.Cards); // Even an unmeasured old Loaded control must now defer.
        Assert.Equal(40250, deep.ViewportTaskId);
        taskReads.Clear();
        deep.SetTaskReadAdmission(true);
        await deep.LoadMoreCommand!.ExecuteAsync(null);
        Assert.Equal(1, headerProofs);
        Assert.Equal(outcome is "neighbor" or "neighbor-missing" ? 2 : 1, taskReads.Count);
        if (outcome == "neighbor")
        {
            Assert.Equal(new int?[] { 40250, 40251 }, taskReads);
            Assert.Equal("40251", deep.Cards[0].Id);
            Assert.Equal(40251, deep.ViewportTaskId);
            Assert.Equal(7, deep.ViewportTaskOffset);
            Assert.Equal(999, deep.TotalCount);
            Assert.True(deep.IsTaskWindowCurrent);
        }
        else if (outcome == "empty")
        {
            Assert.Empty(deep.Cards);
            Assert.Null(deep.ViewportTaskId);
            Assert.Equal(0, deep.TotalCount);
            Assert.True(deep.IsTaskWindowCurrent);
        }
        else if (outcome == "owner-replaced")
        {
            Assert.Empty(deep.Cards);
            Assert.False(deep.IsTaskWindowCurrent);
        }
        else Assert.Empty(model.BoardColumns);
    }
}
