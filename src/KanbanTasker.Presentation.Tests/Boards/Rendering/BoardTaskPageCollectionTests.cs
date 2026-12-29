using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class BoardTaskPageCollectionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TaskFailureForwardingIsCurrentOwnerScoped(bool loseOwnership)
    {
        var held = new TaskCompletionSource<PageDto<TaskSummaryDto>>();
        var owner = true;
        var reader = new Reader { ReadTasks = (_, _) => held.Task };
        using var state = Create(reader, owner: () => owner);
        var failures = new List<BoardTaskReadFailure>();
        state.TaskReadFailed += (sender, failure) => { Assert.Same(state, sender); failures.Add(failure); };
        await state.LoadColumnsAsync();
        var read = state.Columns[0].Tasks.LoadMoreAsync();
        if (loseOwnership) owner = false;
        held.SetException(new HttpRequestException("private token URL and account"));
        await read;
        if (loseOwnership) Assert.Empty(failures);
        else Assert.Equal(BoardTaskReadFailureCategory.Transport, Assert.Single(failures).Category);
    }

    [Fact]
    public async Task RejectedOpaqueContinuationReportsOnlyItsSanitizedCategoryAndStatus()
    {
        var reader = new Reader
        {
            ReadTasks = (_, page) => page.Cursor is null
                ? Task.FromResult(new PageDto<TaskSummaryDto>([TaskRow(1)], "opaque-private-cursor", "v1", 2))
                : Task.FromException<PageDto<TaskSummaryDto>>(new KanbanTasker.Api.Client.KanbanApiException(
                    System.Net.HttpStatusCode.BadRequest, "private-account-token", "paging_cursor_invalid"))
        };
        using var state = Create(reader);
        var failures = new List<BoardTaskReadFailure>();
        state.TaskReadFailed += (_, failure) => failures.Add(failure);
        await state.LoadColumnsAsync();
        var tasks = state.Columns[0].Tasks;
        await tasks.LoadMoreAsync();
        await tasks.LoadMoreAsync();
        var failure = Assert.Single(failures);
        Assert.Equal(BoardTaskReadFailureCategory.ContinuationRejected, failure.Category);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, failure.StatusCode);
        Assert.True(tasks.RequiresRefresh);
        Assert.Single(tasks.Items);
        Assert.DoesNotContain("private", System.Text.Json.JsonSerializer.Serialize(failure));
    }

    [Fact]
    public async Task CatalogPreservesServerOrderCountsAndLazyIndependentWindows()
    {
        var reader = new Reader
        {
            ReadColumns = (_, page) => Task.FromResult(new PageDto<BoardColumnSummaryDto>(
                page.Cursor is null ? [Column("Z", 500), Column("A", 0)] : [Column("Orphan", 6)],
                page.Cursor is null ? "next" : null, "v1", page.Cursor is null ? 3 : null))
        };
        using var state = Create(reader);
        await state.LoadColumnsAsync();
        Assert.Equal(["Z", "A"], state.Columns.Select(column => column.Summary.Name));
        Assert.Equal(500, state.Columns[0].Summary.TaskCount);
        Assert.Equal(0, reader.TaskReads);
        await state.Columns[0].Tasks.LoadMoreAsync();
        Assert.Equal(1, reader.TaskReads);
        Assert.Empty(state.Columns[1].Tasks.Items);
        await state.LoadColumnsAsync();
        Assert.Equal(["Z", "A", "Orphan"], state.Columns.Select(column => column.Summary.Name));
        Assert.Single(state.Columns[0].Tasks.Items);
        Assert.Equal(3, state.Catalog.TotalCount);
    }

    [Fact]
    public async Task QuerySnapshotCannotBeChangedByCallerOrAnotherColumn()
    {
        var query = new TaskSearchOptions { BoardId = 7, Query = "initial", Archive = "archived", Sort = "due-date", TimeZoneId = "America/New_York" };
        var reader = new Reader();
        using var state = Create(reader, query);
        query.Query = "changed";
        await state.LoadColumnsAsync();
        await state.Columns[0].Tasks.LoadMoreAsync();
        Assert.Equal("initial", reader.LastTaskQuery!.Query);
        Assert.Equal("archived", reader.LastTaskQuery.Archive);
        Assert.Equal("due-date", reader.LastTaskQuery.Sort);
        Assert.Equal("America/New_York", reader.LastTaskQuery.TimeZoneId);
        Assert.Equal("OPEN", reader.LastTaskQuery.ColumnGroup);
        Assert.Null(query.ColumnGroup);
    }

    [Fact]
    public async Task LateOwnerResponseCannotPublishCards()
    {
        var reply = new TaskCompletionSource<PageDto<TaskSummaryDto>>();
        var reader = new Reader { ReadTasks = (_, _) => reply.Task };
        var current = true;
        using var state = Create(reader, owner: () => current);
        await state.LoadColumnsAsync();
        var column = state.Columns[0];
        var pending = column.Tasks.LoadMoreAsync();
        current = false;
        reply.SetResult(new([TaskRow(1)], null, "v1", 1));
        await pending;
        Assert.Empty(column.Tasks.Items);
    }

    [Fact]
    public async Task ChangedRevisionCannotMixNewTasksWithOldColumnCountsOrLoop()
    {
        var reader = new Reader { ReadTasks = (_, _) => Task.FromResult(new PageDto<TaskSummaryDto>([TaskRow(1)], null, "v2", 1)) };
        using var state = Create(reader);
        await state.LoadColumnsAsync();
        var column = state.Columns[0];
        await column.Tasks.LoadMoreAsync();
        await column.Tasks.LoadMoreAsync();
        Assert.Equal(1, reader.TaskReads);
        Assert.True(column.Tasks.RequiresRefresh);
        Assert.Empty(column.Tasks.Items);
    }

    [Fact]
    public async Task RefreshReconcilesReorderedColumnsAndInvalidatesOldReaders()
    {
        var refreshed = false;
        var pending = new TaskCompletionSource<PageDto<TaskSummaryDto>>();
        var reader = new Reader
        {
            ReadColumns = (_, _) => Task.FromResult(new PageDto<BoardColumnSummaryDto>(
                refreshed ? [Column("B", 1), Column("A", 1)] : [Column("A", 1), Column("B", 1)], null,
                refreshed ? "v2" : "v1", 2)),
            ReadTasks = (_, _) => pending.Task
        };
        using var state = Create(reader);
        await state.LoadColumnsAsync();
        var old = state.Columns[0];
        var oldRead = old.Tasks.LoadMoreAsync();
        refreshed = true;
        await state.RefreshAsync();
        pending.SetResult(new([TaskRow(1)], null, "v1", 1));
        await oldRead;
        Assert.Equal(["B", "A"], state.Columns.Select(column => column.Summary.Name));
        Assert.All(state.Columns, column => Assert.Empty(column.Tasks.Items));
        Assert.DoesNotContain(old, state.Columns);
    }

    [Fact]
    public async Task ReadConcurrencyIsBoundedAndQueuedWorkChecksOwnerBeforeDispatch()
    {
        var pending = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new Reader
        {
            ReadColumns = (_, _) => Task.FromResult(new PageDto<BoardColumnSummaryDto>(
                Enumerable.Range(1, 8).Select(id => Column(id.ToString(), 1)).ToList(), null, "v1", 8)),
            ReadTasks = (_, _) => pending.Task
        };
        var current = true;
        using var state = Create(reader, owner: () => current);
        await state.LoadColumnsAsync();
        var reads = state.Columns.Select(column => column.Tasks.LoadMoreAsync()).ToList();
        Assert.Equal(4, reader.TaskReads);
        current = false;
        pending.SetResult(new([], null, "v1", 0));
        await Task.WhenAll(reads);
        Assert.Equal(4, reader.TaskReads);
        Assert.All(state.Columns, column => Assert.Empty(column.Tasks.Items));
    }

    [Fact]
    public async Task ForeignBoardRowsAreRejectedBeforePublication()
    {
        var reader = new Reader { ReadTasks = (_, _) => Task.FromResult(new PageDto<TaskSummaryDto>([TaskRow(1) with { BoardId = 99 }], null, "v1", 1)) };
        using var state = Create(reader);
        await state.LoadColumnsAsync();
        await state.Columns[0].Tasks.LoadMoreAsync();
        Assert.True(state.Columns[0].Tasks.HasError);
        Assert.Empty(state.Columns[0].Tasks.Items);
    }

    private static BoardTaskPageCollection Create(Reader reader, TaskSearchOptions? query = null, Func<bool>? owner = null)
    {
        var state = new BoardTaskPageCollection();
        state.Reset(reader, 4, 7, query ?? new() { BoardId = 7 }, new(1, 2), owner ?? (() => true));
        return state;
    }

    [Fact]
    public async Task ExplicitViewportRefreshSeeksTaskAndColumnWithoutEnumeratingPrefix()
    {
        var reader = new Reader();
        using var state = new BoardTaskPageCollection();
        state.Reset(reader, 4, 7, new() { BoardId = 7 }, new(1, 2), () => true,
            new(91), new Dictionary<string, int> { ["1:OPEN"] = 9001 });
        await state.LoadColumnsAsync();
        await state.Columns[0].Tasks.LoadMoreAsync();
        Assert.Equal(91, reader.LastColumnAnchor!.AnchorColumnId);
        Assert.Equal(9001, reader.LastTaskQuery!.AnchorTaskId);
        Assert.Equal(1, reader.TaskReads);
        Assert.Equal("Open", state.DefaultCategory);
        Assert.True(state.IsAnchoredWindow);
    }

    [Fact]
    public async Task AnchorMissingAuthoritativeDefaultMetadataFailsExplicitly()
    {
        var reader = new Reader { AnchorDefaultCategory = null };
        using var state = new BoardTaskPageCollection();
        state.Reset(reader, 4, 7, new(), new(1, 2), () => true, new(91));
        await state.LoadColumnsAsync();
        Assert.True(state.Catalog.HasError);
        Assert.Empty(state.Columns);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(300)]
    public async Task RetainedPrefixStagesRealCursorChainBeforeAtomicPublication(int retainedRows)
    {
        var pending = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cursors = new List<string?>();
        var reader = new Reader
        {
            ReadTasks = (_, request) =>
            {
                Assert.Equal(50, request.PageSize);
                cursors.Add(request.Cursor);
                var offset = request.Cursor is null ? 0 : int.Parse(request.Cursor);
                if (offset == 50)
                {
                    secondRead.SetResult();
                    return pending.Task;
                }
                return System.Threading.Tasks.Task.FromResult(PrefixPage(offset));
            }
        };
        using var state = new BoardTaskPageCollection();
        state.Reset(reader, 4, 7, new(), new(1, 2), () => true,
            taskPrefixCounts: new Dictionary<string, int> { ["1:OPEN"] = retainedRows });
        await state.LoadColumnsAsync();
        var tasks = state.Columns[0].Tasks;
        var load = tasks.LoadMoreAsync();
        await secondRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(tasks.Items);
        pending.SetResult(PrefixPage(50));
        await load;
        Assert.Equal(retainedRows, tasks.Items.Count);
        Assert.False(tasks.IsAnchoredWindow);
        Assert.Null(reader.LastTaskQuery!.AnchorTaskId);
        Assert.Equal(Enumerable.Range(0, cursors.Count).Select(index => index == 0 ? null : (index * 50).ToString()), cursors);
        var countBeforeRead = cursors.Count;
        await tasks.LoadMoreAsync();
        if (retainedRows == 300)
        {
            Assert.Equal(countBeforeRead, cursors.Count); // No viewport means no safe eviction.
            Assert.Equal(300, tasks.Items.Count);
        }
        else
        {
            Assert.Equal(retainedRows.ToString(), cursors[^1]);
            Assert.Equal(retainedRows + 1, tasks.Items[retainedRows].Id);
        }

        PageDto<TaskSummaryDto> PrefixPage(int offset) => new(
            Enumerable.Range(offset + 1, 50).Select(TaskRow).ToArray(), (offset + 50).ToString(), "v1", offset == 0 ? 1000 : null);
    }

    [Fact]
    public async Task RetainedPrefixDoesNotPublishPartialRowsWhenSecondPageFails()
    {
        var reads = 0;
        var reader = new Reader
        {
            ReadTasks = (_, request) => ++reads == 1
                ? System.Threading.Tasks.Task.FromResult(new PageDto<TaskSummaryDto>(Enumerable.Range(1, 50).Select(TaskRow).ToArray(), "second", "v1", 500))
                : System.Threading.Tasks.Task.FromException<PageDto<TaskSummaryDto>>(new KanbanTasker.Api.Client.KanbanApiException(
                    System.Net.HttpStatusCode.TooManyRequests, "Wait", "rate_limited"))
        };
        using var state = new BoardTaskPageCollection();
        state.Reset(reader, 4, 7, new(), new(1, 2), () => true,
            taskPrefixCounts: new Dictionary<string, int> { ["1:OPEN"] = 200 });
        await state.LoadColumnsAsync();
        await state.Columns[0].Tasks.LoadMoreAsync();
        Assert.Equal(2, reads);
        Assert.Empty(state.Columns[0].Tasks.Items);
        Assert.True(state.Columns[0].Tasks.HasError);
        Assert.False(state.Columns[0].Tasks.IsAccessDenied);
    }

    [Fact]
    public async Task PreviouslyAnchoredPrefixStagesFromActualRetainedOrigin()
    {
        var cursors = new List<string?>();
        var reader = new Reader
        {
            ReadTasks = (query, page) =>
            {
                Assert.Equal(9001, query.AnchorTaskId);
                Assert.Equal(50, page.PageSize);
                cursors.Add(page.Cursor);
                var start = page.Cursor is null ? 9001 : int.Parse(page.Cursor);
                return System.Threading.Tasks.Task.FromResult(new PageDto<TaskSummaryDto>(
                    Enumerable.Range(start, 50).Select(TaskRow).ToArray(), (start + 50).ToString(), "v1", page.Cursor is null ? 10000 : null,
                    IsAnchoredWindow: true));
            }
        };
        using var state = new BoardTaskPageCollection();
        state.Reset(reader, 4, 7, new(), new(1, 2), () => true, new(91),
            new Dictionary<string, int> { ["1:OPEN"] = 9001 },
            taskPrefixCounts: new Dictionary<string, int> { ["1:OPEN"] = 200 });
        await state.LoadColumnsAsync();
        await state.Columns[0].Tasks.LoadMoreAsync();
        Assert.Equal(new string?[] { null, "9051", "9101", "9151" }, cursors);
        Assert.Equal(9001, state.Columns[0].Tasks.Items[0].Id);
        Assert.Equal(200, state.Columns[0].Tasks.Items.Count);
        Assert.True(state.Columns[0].Tasks.HasEarlierResults);
    }

    [Fact]
    public async Task MixedPrefixRevisionDelegatesToBoardOwnerWithoutStaleCatalogRetry()
    {
        var reads = 0;
        var recoveries = 0;
        var reader = new Reader
        {
            ReadTasks = (_, request) =>
            {
                reads++;
                var second = request.Cursor is not null;
                var version = second ? "other" : "v1";
                return System.Threading.Tasks.Task.FromResult(new PageDto<TaskSummaryDto>(
                    Enumerable.Range(second ? 51 : 1, 50).Select(TaskRow).ToArray(), second ? "third" : "second", version, second ? null : 500));
            }
        };
        using var state = new BoardTaskPageCollection();
        state.RevisionChanged += (_, _) => recoveries++;
        state.Reset(reader, 4, 7, new(), new(1, 2), () => true,
            taskPrefixCounts: new Dictionary<string, int> { ["1:OPEN"] = 200 });
        await state.LoadColumnsAsync();
        await state.Columns[0].Tasks.LoadMoreAsync();
        Assert.Equal(2, reads);
        Assert.Equal(1, recoveries);
        Assert.Empty(state.Columns[0].Tasks.Items);
        Assert.True(state.Columns[0].Tasks.RequiresRefresh);
    }

    [Fact]
    public async Task ColumnReadsShareExactCooldownWithoutAutomaticRetryAndOwnerResetReleasesIt()
    {
        var clock = new BoardPagingClock();
        var reads = 0;
        var throttle = true;
        var reader = new Reader
        {
            ReadColumns = (_, _) => System.Threading.Tasks.Task.FromResult(new PageDto<BoardColumnSummaryDto>(
                [Column("Open", 10), Column("Review", 10)], null, "v1", 2)),
            ReadTasks = (_, _) =>
            {
                reads++;
                return throttle ? System.Threading.Tasks.Task.FromException<PageDto<TaskSummaryDto>>(new KanbanTasker.Api.Client.KanbanApiException(
                    System.Net.HttpStatusCode.TooManyRequests, "Wait", "rate_limited", retryAfter: TimeSpan.FromSeconds(125)))
                    : System.Threading.Tasks.Task.FromResult(new PageDto<TaskSummaryDto>([TaskRow(1)], null, "v1", 1));
            }
        };
        using var state = new BoardTaskPageCollection(clock);
        var cooldownNotifications = 0;
        state.CooldownChanged += (_, _) => cooldownNotifications++;
        state.Reset(reader, 4, 7, new(), new(1, 2), () => true);
        await state.LoadColumnsAsync();
        await System.Threading.Tasks.Task.WhenAll(state.Columns.Select(column => column.Tasks.LoadMoreAsync()));
        Assert.Equal(1, reads);
        Assert.All(state.Columns, column => Assert.True(column.Tasks.HasError));
        Assert.All(state.Columns, column => Assert.Equal(System.Net.HttpStatusCode.TooManyRequests, column.Tasks.ErrorStatusCode));
        Assert.Equal(clock.GetUtcNow().AddSeconds(125), state.RetryNotBefore);
        Assert.True(state.IsReadCooldownActive);
        Assert.True(cooldownNotifications >= 2);
        throttle = false;
        clock.Advance(TimeSpan.FromSeconds(124));
        Assert.Equal(TimeSpan.FromSeconds(1), state.CooldownRemaining);
        await state.Columns[1].Tasks.LoadMoreAsync();
        Assert.Equal(1, reads);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(state.IsReadCooldownActive);
        Assert.Equal(1, reads);
        await state.Columns[1].Tasks.LoadMoreAsync();
        Assert.Equal(2, reads);
        throttle = true;
        await state.Columns[0].Tasks.LoadMoreAsync();
        Assert.Equal(3, reads);
        throttle = false;
        state.Reset(reader, 5, 8, new(), new(2, 3), () => true);
        Assert.Null(state.RetryNotBefore);
        // A replacement owner cannot inherit the former owner's cooldown.
        reader.ReadColumnsOverride = (_, _) => System.Threading.Tasks.Task.FromResult(new PageDto<BoardColumnSummaryDto>(
            [Column("Open", 10) with { BoardId = 8 }], null, "v1", 1));
        reader.ReadTasksOverride = (_, _) =>
        {
            reads++;
            return System.Threading.Tasks.Task.FromResult(new PageDto<TaskSummaryDto>([TaskRow(1) with { BoardId = 8 }], null, "v1", 1));
        };
        await state.LoadColumnsAsync();
        await state.Columns[0].Tasks.LoadMoreAsync();
        Assert.Equal(4, reads);
        Assert.False(state.Columns[0].Tasks.HasError);
    }

    private sealed class BoardPagingClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 9, 30, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan elapsed) => _now += elapsed;
    }

    [Fact]
    public async Task SameQueryRefreshPreservesCooldownBeforeCatalogDispatch()
    {
        var clock = new BoardPagingClock();
        var catalogReads = 0;
        var reader = new Reader
        {
            ReadColumns = (_, _) =>
            {
                catalogReads++;
                return System.Threading.Tasks.Task.FromResult(new PageDto<BoardColumnSummaryDto>([Column("Open", 10)], null, "v1", 1));
            },
            ReadTasks = (_, _) => System.Threading.Tasks.Task.FromException<PageDto<TaskSummaryDto>>(new KanbanTasker.Api.Client.KanbanApiException(
                System.Net.HttpStatusCode.TooManyRequests, "Wait", "rate_limited", retryAfter: TimeSpan.FromSeconds(125)))
        };
        using var state = new BoardTaskPageCollection(clock);
        state.Reset(reader, 4, 7, new(), new(1, 2), () => true);
        await state.LoadColumnsAsync();
        await state.Columns[0].Tasks.LoadMoreAsync();
        state.Reset(reader, 4, 7, new(), new(1, 2), () => true, preserveReadCooldown: true);
        await state.LoadColumnsAsync();
        Assert.Equal(1, catalogReads);
        Assert.True(state.Catalog.HasError);
        clock.Advance(TimeSpan.FromSeconds(125));
        Assert.Equal(1, catalogReads);
        await state.LoadColumnsAsync();
        Assert.Equal(2, catalogReads);
        Assert.False(state.Catalog.HasError);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(400)]
    public async Task OldOwnerContinuationFailureCannotMutateReplacementOwner(int status)
    {
        var pending = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var replacement = false;
        var reads = 0;
        var reader = new Reader
        {
            ReadTasks = (_, request) =>
            {
                reads++;
                if (!replacement && request.Cursor is not null)
                {
                    started.SetResult();
                    return pending.Task;
                }
                return System.Threading.Tasks.Task.FromResult(new PageDto<TaskSummaryDto>(
                    Enumerable.Range(1, 50).Select(TaskRow).ToArray(), "second", "v1", 500));
            }
        };
        using var state = new BoardTaskPageCollection();
        state.Reset(reader, 4, 7, new(), new(1, 2), () => true,
            taskPrefixCounts: new Dictionary<string, int> { ["1:OPEN"] = 200 });
        await state.LoadColumnsAsync();
        var old = state.Columns[0];
        var load = old.Tasks.LoadMoreAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        replacement = true;
        state.Reset(reader, 4, 7, new(), new(2, 3), () => true);
        await state.LoadColumnsAsync();
        pending.SetException(new KanbanTasker.Api.Client.KanbanApiException((System.Net.HttpStatusCode)status,
            "Rejected", status == 400 ? "paging_cursor_invalid" : "rate_limited", retryAfter: TimeSpan.FromSeconds(125)));
        await load;
        await state.Columns[0].Tasks.LoadMoreAsync();
        Assert.Equal(3, reads);
        Assert.Equal(50, state.Columns[0].Tasks.Items.Count);
        Assert.False(state.Columns[0].Tasks.HasError);
        Assert.Empty(old.Tasks.Items);
    }

    [Theory]
    [InlineData(false, 400, "paging_cursor_invalid", false, false)]
    [InlineData(true, 400, "paging_cursor_invalid", true, false)]
    [InlineData(true, 400, "paging_request_invalid", false, false)]
    [InlineData(true, 401, "paging_cursor_invalid", false, true)]
    [InlineData(true, 403, "paging_cursor_invalid", false, true)]
    public async Task OnlyCurrentOwnedContinuationInvalidityDelegatesToBoardRecovery(bool continuation, int status,
        string code, bool recoveryExpected, bool deniedExpected)
    {
        var reads = 0;
        var recoveries = 0;
        var reader = new Reader
        {
            ReadTasks = (_, page) =>
            {
                reads++;
                if (continuation && page.Cursor is null)
                    return System.Threading.Tasks.Task.FromResult(new PageDto<TaskSummaryDto>([TaskRow(1)], "server-issued", "v1", 500));
                return System.Threading.Tasks.Task.FromException<PageDto<TaskSummaryDto>>(new KanbanTasker.Api.Client.KanbanApiException(
                    (System.Net.HttpStatusCode)status, "Invalid", code));
            }
        };
        using var state = new BoardTaskPageCollection();
        state.RevisionChanged += (_, _) => recoveries++;
        state.Reset(reader, 4, 7, new(), new(1, 2), () => true);
        await state.LoadColumnsAsync();
        var tasks = state.Columns[0].Tasks;
        await tasks.LoadMoreAsync();
        if (continuation) await tasks.LoadMoreAsync();
        Assert.Equal(continuation ? 2 : 1, reads);
        Assert.Equal(recoveryExpected ? 1 : 0, recoveries);
        Assert.Equal(deniedExpected, tasks.IsAccessDenied);
        Assert.Equal(recoveryExpected || deniedExpected, tasks.RequiresRefresh);
        Assert.Equal(continuation && !deniedExpected ? 1 : 0, tasks.Items.Count);
        Assert.True(tasks.HasError);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("oversized")]
    [InlineData("loop")]
    public async Task LocalMalformedOrLoopingCursorDoesNotEnterExpiryRecovery(string scenario)
    {
        var reads = 0;
        var recoveries = 0;
        var link = scenario == "oversized" ? new string('x', 4097) : scenario == "loop" ? "repeat" : scenario;
        var reader = new Reader
        {
            ReadTasks = (_, request) =>
            {
                reads++;
                return System.Threading.Tasks.Task.FromResult(new PageDto<TaskSummaryDto>(
                    Enumerable.Range(request.Cursor is null ? 1 : 51, 50).Select(TaskRow).ToArray(), link, "v1", 500));
            }
        };
        using var state = new BoardTaskPageCollection();
        state.RevisionChanged += (_, _) => recoveries++;
        state.Reset(reader, 4, 7, new(), new(1, 2), () => true,
            taskPrefixCounts: new Dictionary<string, int> { ["1:OPEN"] = 200 });
        await state.LoadColumnsAsync();
        await state.Columns[0].Tasks.LoadMoreAsync();
        Assert.Equal(scenario == "loop" ? 2 : 1, reads);
        Assert.Equal(0, recoveries);
        Assert.True(state.Columns[0].Tasks.HasError);
        Assert.False(state.Columns[0].Tasks.RequiresRefresh);
        Assert.Empty(state.Columns[0].Tasks.Items);
    }

    [Fact]
    public async Task ExpiredOwnedCatalogContinuationDelegatesWithoutReusingRejectedLink()
    {
        var reads = 0;
        var recoveries = 0;
        var reader = new Reader
        {
            ReadColumns = (_, request) =>
            {
                reads++;
                return request.Cursor is null
                    ? System.Threading.Tasks.Task.FromResult(new PageDto<BoardColumnSummaryDto>([Column("Open", 10)], "server-issued", "v1", 500))
                    : System.Threading.Tasks.Task.FromException<PageDto<BoardColumnSummaryDto>>(new KanbanTasker.Api.Client.KanbanApiException(
                        System.Net.HttpStatusCode.BadRequest, "Expired", "paging_cursor_invalid"));
            }
        };
        using var state = new BoardTaskPageCollection();
        state.RevisionChanged += (_, _) => recoveries++;
        state.Reset(reader, 4, 7, new(), new(1, 2), () => true);
        await state.LoadColumnsAsync();
        await state.LoadColumnsAsync();
        await state.LoadColumnsAsync();
        Assert.Equal(2, reads);
        Assert.Equal(1, recoveries);
        Assert.Single(state.Catalog.Items);
        Assert.True(state.Catalog.RequiresRefresh);
        Assert.False(state.Catalog.IsAccessDenied);
    }

    [Fact]
    public async Task AnchoredPrefixAndMoveProofKeepTheirOwnExactContinuationBindings()
    {
        var continuations = 0;
        var reader = new Reader
        {
            ReadTasks = (query, request) =>
            {
                var binding = $"{request.PageSize}:{query.AnchorTaskId}:{query.Query}:{query.ColumnGroup}";
                var offset = 0;
                if (request.Cursor is { } cursor)
                {
                    continuations++;
                    Assert.StartsWith(binding + ":", cursor);
                    offset = int.Parse(cursor[(cursor.LastIndexOf(':') + 1)..]);
                }
                var rows = Enumerable.Range(query.AnchorTaskId!.Value + offset, request.PageSize).Select(TaskRow).ToArray();
                return Task.FromResult(new PageDto<TaskSummaryDto>(rows, $"{binding}:{offset + rows.Length}", "v1", 1000,
                    IsAnchoredWindow: true));
            }
        };
        using var state = new BoardTaskPageCollection();
        state.Reset(reader, 4, 7, new() { BoardId = 7, Query = "owned filter", Archive = "active", Sort = "manual" }, new(1, 2), () => true,
            taskAnchors: new Dictionary<string, int> { ["1:OPEN"] = 77 },
            taskPrefixCounts: new Dictionary<string, int> { ["1:OPEN"] = 200 });
        await state.LoadColumnsAsync();
        var column = Assert.Single(state.Columns);
        await column.Tasks.LoadMoreAsync();
        Assert.Equal(200, column.Tasks.Items.Count);
        var proof = await state.ReadMoveDestinationAsync(column, 88, CancellationToken.None);
        Assert.Equal(3, proof.Items.Count);
        Assert.Equal(88, proof.Items[0].Id);
        await column.Tasks.LoadMoreAsync();
        Assert.Equal(4, continuations);
        Assert.Equal(250, column.Tasks.Items.Count);
        Assert.Equal(277, column.Tasks.Items[200].Id);
        Assert.False(column.Tasks.HasError);
    }

    private static BoardColumnSummaryDto Column(string name, long count) => new(1, 7, name, name.ToUpperInvariant(), 0, 0, 260, "", false, false, false, count) { DefaultCategory = "Open" };
    private static TaskSummaryDto TaskRow(int id) => new(id, 7, "Title", "Preview", "Open", 1024, "High", "", false, false,
        null, null, null, null, null, null, null, 0, 0, 0, 0, "None", "", 1, "", null, []);

    private sealed class Reader : IClientBoardTaskPageReader, IClientBoardAnchorPageReader
    {
        public string? AnchorDefaultCategory { get; init; } = "Open";
        public BoardColumnPageAnchor? LastColumnAnchor;
        public Func<TaskSearchOptions, PageRequest, Task<PageDto<BoardColumnSummaryDto>>> ReadColumns { get; init; } =
            (_, _) => Task.FromResult(new PageDto<BoardColumnSummaryDto>([Column("Open", 10)], null, "v1", 1));
        public Func<TaskSearchOptions, PageRequest, Task<PageDto<TaskSummaryDto>>> ReadTasks { get; init; } =
            (_, _) => Task.FromResult(new PageDto<TaskSummaryDto>([TaskRow(1)], "more", "v1", 10));
        public Func<TaskSearchOptions, PageRequest, Task<PageDto<BoardColumnSummaryDto>>>? ReadColumnsOverride;
        public Func<TaskSearchOptions, PageRequest, Task<PageDto<TaskSummaryDto>>>? ReadTasksOverride;
        public int TaskReads;
        public TaskSearchOptions? LastTaskQuery;
        public Task<bool> SupportsTaskPagesAsync(int workspaceId, CancellationToken token, ClientBillingAccountContext account) => Task.FromResult(true);
        public Task<TaskMetadataDto> ReadTaskMetadataAsync(int workspaceId, int taskId, CancellationToken token, ClientBillingAccountContext account) => throw new NotSupportedException();
        public Task<PageDto<BoardColumnSummaryDto>> ReadBoardColumnsPageAsync(int workspaceId, int boardId, TaskSearchOptions query,
            PageRequest page, CancellationToken token, ClientBillingAccountContext account) => (ReadColumnsOverride ?? ReadColumns)(query, page);
        public async Task<PageDto<BoardColumnSummaryDto>> ReadAnchoredBoardColumnsPageAsync(int workspaceId, int boardId, TaskSearchOptions query,
            PageRequest page, BoardColumnPageAnchor anchor, CancellationToken token, ClientBillingAccountContext account)
        {
            LastColumnAnchor = anchor;
            var result = await ReadColumns(query, page);
            return result with { IsAnchoredWindow = true, Items = result.Items.Select(row => row with { DefaultCategory = AnchorDefaultCategory }).ToArray() };
        }
        public Task<PageDto<TaskSummaryDto>> ReadTasksPageAsync(int workspaceId, TaskSearchOptions query, PageRequest page,
            CancellationToken token, ClientBillingAccountContext account)
        {
            Interlocked.Increment(ref TaskReads);
            LastTaskQuery = query;
            return (ReadTasksOverride ?? ReadTasks)(query, page);
        }
    }
}
