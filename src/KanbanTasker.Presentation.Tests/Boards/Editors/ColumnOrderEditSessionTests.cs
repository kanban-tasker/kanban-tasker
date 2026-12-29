using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class ColumnOrderEditSessionTests
{
    [Fact]
    public async Task NaturalScrollVisitsEveryColumnBothWaysAndPreservesUnsavedMove()
    {
        using var session = new ColumnOrderEditSession(new WindowReader(), 11, 7, new(1, 1), () => true);
        await session.LoadMoreAsync();
        Assert.True(await session.MoveAsync(1, 1));
        var selected = session.SelectedColumn;
        var request = session.BuildRequest();
        var seen = new HashSet<int>();
        while (true)
        {
            foreach (var column in session.Columns) seen.Add(column.Id);
            Assert.InRange(session.Columns.Count, 1, ColumnOrderEditSession.MaximumRetainedColumns);
            if (!session.CanLoadMore) break;
            session.CaptureViewport(session.Pages.Items[^1].Id);
            await session.LoadMoreAsync();
        }
        Assert.Equal(1000, seen.Count);
        seen.Clear();
        while (true)
        {
            foreach (var column in session.Columns) seen.Add(column.Id);
            Assert.InRange(session.Columns.Count, 1, ColumnOrderEditSession.MaximumRetainedColumns);
            if (!session.CanLoadPrevious) break;
            session.CaptureViewport(session.Pages.Items[0].Id);
            await session.LoadPreviousAsync();
        }
        Assert.Equal(1000, seen.Count);
        Assert.Same(selected, session.SelectedColumn);
        Assert.Equal(request.CollectionVersion, session.BuildRequest().CollectionVersion);
        Assert.Equal(request.Moves, session.BuildRequest().Moves);
        Assert.Equal([2, 1], session.Columns.Take(2).Select(column => column.Id));
        Assert.Empty(session.StatusMessage);
    }

    [Fact]
    public async Task HeaderSeekLoadsExactColumnWithoutWalkingEarlierPagesAndCanScrollBack()
    {
        var reader = new WindowReader();
        using var session = new ColumnOrderEditSession(reader, 11, 7, new(1, 1), () => true);
        await session.LoadAroundAsync(751);
        Assert.Equal(1, reader.Calls);
        Assert.Equal(751, session.Pages.Items[0].Id);
        Assert.True(session.SelectColumn(session.Columns[0]));
        session.CaptureViewport(751);
        await session.LoadPreviousAsync();
        Assert.Equal(701, session.Pages.Items[0].Id);
        Assert.Equal(751, session.VisibleColumnId);
        Assert.Equal(751, session.SelectedColumn!.Id);
        Assert.False(session.HasChanges);
    }

    [Fact]
    public async Task ForwardAndBackwardScrollRetainViewportWithoutSelectingAnIncomingColumn()
    {
        using var session = new ColumnOrderEditSession(new WindowReader(), 11, 7, new(1, 1), () => true);
        await session.LoadMoreAsync();
        var selected = session.Columns[0];
        Assert.True(session.SelectColumn(selected));
        await session.LoadMoreAsync();
        session.CaptureViewport(91);
        await session.LoadMoreAsync();
        Assert.Equal(51, session.Pages.Items[0].Id);
        Assert.Equal(91, session.VisibleColumnId);
        Assert.Contains(session.Pages.Items, column => column.Id == 91);
        session.CaptureViewport(51);
        await session.LoadPreviousAsync();
        Assert.Equal(1, session.Pages.Items[0].Id);
        Assert.Equal(51, session.VisibleColumnId);
        Assert.Same(selected, session.SelectedColumn);
        Assert.False(session.HasChanges);
        Assert.True(session.CanSave);
    }

    [Fact]
    public async Task FailedScrollPreventsIncomingSelectionUntilExplicitRecovery()
    {
        var reader = new WindowReader();
        using var session = new ColumnOrderEditSession(reader, 11, 7, new(1, 1), () => true);
        await session.LoadMoreAsync();
        var selected = session.Columns[0];
        Assert.True(session.SelectColumn(selected));
        reader.Failure = new KanbanApiException(HttpStatusCode.TooManyRequests, "Read throttled");
        await session.LoadMoreAsync();
        Assert.False(session.SelectColumn(session.Columns[1]));
        Assert.Same(selected, session.SelectedColumn);
        Assert.False(session.CanSave);
        await session.RetryAsync();
        Assert.True(session.CanSave);
        Assert.Equal(selected.Id, session.SelectedColumn!.Id);
        Assert.False(session.HasChanges);
    }

    [Fact]
    public async Task MovingPastLoadedBoundaryLoadsNextPageAndBuildsIntentNotPartialOrder()
    {
        var reader = new Reader();
        using var session = new ColumnOrderEditSession(reader, 11, 7, new(1, 1), () => true);
        await session.LoadMoreAsync();
        Assert.Single(session.Columns);
        Assert.True(await session.MoveAsync(1, 1));
        Assert.Equal([2, 1], session.Columns.Select(column => column.Id));
        var request = session.BuildRequest();
        Assert.Equal("1", request.CollectionVersion);
        Assert.Equal(new ColumnOrderIntentDto(1, Direction: 1), Assert.Single(request.Moves));
        Assert.Equal(2, reader.Calls);
        Assert.False(session.CanLoadMore);
    }

    [Fact]
    public async Task ChangedRevisionRetainsDraftButCannotBuildSaveRequest()
    {
        var reader = new Reader { NextVersion = "2" };
        using var session = new ColumnOrderEditSession(reader, 11, 7, new(1, 1), () => true);
        await session.LoadMoreAsync();
        Assert.False(await session.MoveAsync(1, 1));
        Assert.Single(session.Columns);
        Assert.NotEmpty(session.Error);
        Assert.Throws<InvalidOperationException>(() => session.BuildRequest());
    }

    [Fact]
    public async Task OwnerReplacementCannotCommitOrLoadMoreDraftState()
    {
        var current = true;
        using var session = new ColumnOrderEditSession(new Reader(), 11, 7, new(1, 1), () => current);
        await session.LoadMoreAsync();
        current = false;
        await Assert.ThrowsAsync<OperationCanceledException>(() => session.MoveAsync(1, 1));
        Assert.Throws<OperationCanceledException>(() => session.BuildRequest());
    }

    [Fact]
    public async Task ThousandHeadersRemainReversibleWithoutRetainingVisitedPages()
    {
        var reader = new WindowReader();
        using var session = new ColumnOrderEditSession(reader, 11, 7, new(1, 1), () => true);
        await session.LoadMoreAsync();
        var selected = session.Columns[0];
        Assert.True(session.SelectColumn(selected));
        while (session.CanLoadMore)
        {
            await session.LoadMoreAsync();
            Assert.InRange(session.Pages.Items.Count, 1, 100);
            Assert.InRange(session.Columns.Count, 1, ColumnOrderEditSession.MaximumRetainedColumns);
        }
        Assert.Equal(1000, session.Pages.Items[^1].Id);
        Assert.Equal(1000L, session.Pages.TotalCount);
        Assert.Same(selected, session.SelectedColumn);
        Assert.Contains(selected, session.Columns);
        Assert.False(session.HasChanges);
        await session.LoadPreviousAsync();
        while (session.CanLoadMore) await session.LoadMoreAsync();
        Assert.Equal(1000, session.Pages.Items[^1].Id);
        while (session.CanLoadPrevious)
        {
            await session.LoadPreviousAsync();
            Assert.InRange(session.Pages.Items.Count, 1, 100);
            Assert.InRange(session.Columns.Count, 1, 201);
        }
        Assert.Equal(1, session.Pages.Items[0].Id);
        Assert.True(reader.BeforeReads > 0);
        await session.LoadBeginningAsync();
        Assert.Equal(50, session.Pages.Items.Count);
        Assert.False(session.HasChanges);
    }

    [Fact]
    public async Task BoundaryDraftSurvivesEvictionRevisitAndBeginningWithoutWriting()
    {
        using var session = new ColumnOrderEditSession(new WindowReader(), 11, 7, new(1, 1), () => true);
        await session.LoadMoreAsync();
        await session.LoadMoreAsync();
        Assert.True(await session.MoveAsync(100, 1));
        Assert.True(session.Columns.ToList().FindIndex(column => column.Id == 101)
            < session.Columns.ToList().FindIndex(column => column.Id == 100));
        while (session.CanLoadMore) await session.LoadMoreAsync();
        Assert.Equal(100, session.SelectedColumn!.Id);
        Assert.True(await session.MoveAsync(100, -1));
        var request = session.BuildRequest();
        Assert.Equal([1, -1], request.Moves.Select(move => move.Direction));
        await session.LoadBeginningAsync();
        Assert.Equal(request.CollectionVersion, session.BuildRequest().CollectionVersion);
        Assert.Equal(request.Moves, session.BuildRequest().Moves);
        Assert.InRange(session.Columns.Count, 1, 201);
        session.Dispose();
        Assert.Empty(session.Columns);
        Assert.Null(session.SelectedColumn);
        Assert.False(session.HasChanges);
    }

    [Fact]
    public async Task HundredDraftLimitPreservesSavableIntentsAndTrueBeginning()
    {
        using var session = new ColumnOrderEditSession(new WindowReader(), 11, 7, new(1, 1), () => true);
        await session.LoadMoreAsync();
        Assert.False(await session.MoveAsync(1, -1));
        for (var index = 0; index < 100; index++)
            Assert.True(await session.MoveAsync(1, index % 2 == 0 ? 1 : -1));
        Assert.False(await session.MoveAsync(1, 1));
        Assert.True(session.CanSave);
        Assert.Equal(100, session.BuildRequest().Moves.Count);
        Assert.Equal("Save these changes before moving more columns.", session.StatusMessage);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task FailedReadCannotSaveOrDiscardCurrentDraftAndExplicitRetryRecovers(HttpStatusCode status)
    {
        var reader = new WindowReader();
        using var session = new ColumnOrderEditSession(reader, 11, 7, new(1, 1), () => true);
        await session.LoadMoreAsync();
        Assert.True(await session.MoveAsync(1, 1));
        var selected = session.SelectedColumn;
        reader.Failure = new KanbanApiException(status, "Read denied");
        await session.LoadMoreAsync();
        Assert.True(session.HasChanges);
        Assert.Same(selected, session.SelectedColumn);
        Assert.NotEmpty(session.Error);
        Assert.False(session.CanSave);
        Assert.Throws<InvalidOperationException>(() => session.BuildRequest());
        await session.RetryAsync();
        Assert.True(session.CanSave);
        Assert.Equal(new ColumnOrderIntentDto(1, Direction: 1), Assert.Single(session.BuildRequest().Moves));
    }

    [Fact]
    public async Task HeldReadAfterOwnerRetiresCannotPublishOrMutateDraft()
    {
        var current = true;
        var reader = new WindowReader();
        using var session = new ColumnOrderEditSession(reader, 11, 7, new(1, 1), () => current);
        await session.LoadMoreAsync();
        Assert.True(await session.MoveAsync(1, 1));
        var ids = session.Columns.Select(column => column.Id).ToArray();
        var held = new TaskCompletionSource<PageDto<BoardColumnSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        reader.Held = held.Task;
        var pending = session.LoadMoreAsync();
        current = false;
        held.SetResult(new([], null, "1", 1000));
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
        Assert.Equal(ids, session.Columns.Select(column => column.Id));
        Assert.True(session.HasChanges);
        Assert.False(session.SelectColumn(session.Columns[0]));
        Assert.Throws<OperationCanceledException>(() => session.BuildRequest());
    }

    private sealed class WindowReader : IClientBoardTaskPageReader, IClientEffectiveBoardPageReader
    {
        private readonly Dictionary<string, int?> _issuedCursors = [];
        public int Calls { get; private set; }
        public int BeforeReads { get; private set; }
        public Exception? Failure { get; set; }
        public Task<PageDto<BoardColumnSummaryDto>>? Held { get; set; }

        public Task<PageDto<BoardColumnSummaryDto>> ReadEffectiveBoardColumnsPageAsync(int workspaceId, int boardId,
            TaskSearchOptions query, PageRequest page, int? anchorColumnId, int? beforeColumnId,
            CancellationToken cancellationToken, ClientBillingAccountContext account)
        {
            Calls++;
            if (Failure is { } failure)
            {
                Failure = null;
                return Task.FromException<PageDto<BoardColumnSummaryDto>>(failure);
            }
            if (Held is { } held)
            {
                Held = null;
                return held;
            }
            if (page.Cursor is { } issued)
            {
                Assert.True(_issuedCursors.TryGetValue(issued, out var boundAnchor));
                Assert.Equal(boundAnchor, anchorColumnId);
            }
            var start = beforeColumnId is { } before ? Math.Max(0, before - 51)
                : page.Cursor is { } cursor ? int.Parse(cursor)
                : anchorColumnId is { } anchor ? anchor - 1 : 0;
            if (beforeColumnId.HasValue) BeforeReads++;
            var rows = Enumerable.Range(start + 1, Math.Min(50, 1000 - start))
                .Select(id => new BoardColumnSummaryDto(id, boardId, $"Column {id}", $"COLUMN{id}",
                    id - 1, 10, 260, "", false, false, false, id)).ToArray();
            var next = beforeColumnId.HasValue ? start > 0 ? start.ToString() : null
                : start + rows.Length < 1000 ? (start + rows.Length).ToString() : null;
            if (next is not null && !beforeColumnId.HasValue) _issuedCursors[next] = anchorColumnId;
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>(rows, next, "1", 1000)
            {
                IsAnchoredWindow = anchorColumnId.HasValue || beforeColumnId.HasValue
            });
        }

        public Task<PageDto<BoardColumnSummaryDto>> ReadBoardColumnsPageAsync(int workspaceId, int boardId,
            TaskSearchOptions query, PageRequest page, CancellationToken cancellationToken, ClientBillingAccountContext account)
            => throw new NotSupportedException();
        public Task<bool> SupportsTaskPagesAsync(int workspaceId, CancellationToken cancellationToken, ClientBillingAccountContext account)
            => throw new NotSupportedException();
        public Task<PageDto<TaskSummaryDto>> ReadTasksPageAsync(int workspaceId, TaskSearchOptions query, PageRequest page,
            CancellationToken cancellationToken, ClientBillingAccountContext account) => throw new NotSupportedException();
        public Task<TaskMetadataDto> ReadTaskMetadataAsync(int workspaceId, int taskId, CancellationToken cancellationToken,
            ClientBillingAccountContext account) => throw new NotSupportedException();
    }

    private sealed class Reader : IClientBoardTaskPageReader, IClientEffectiveBoardPageReader
    {
        public int Calls { get; private set; }
        public string NextVersion { get; init; } = "1";
        public Task<PageDto<BoardColumnSummaryDto>> ReadEffectiveBoardColumnsPageAsync(int workspaceId, int boardId,
            TaskSearchOptions query, PageRequest page, int? anchorColumnId, int? beforeColumnId,
            CancellationToken cancellationToken, ClientBillingAccountContext account)
            => ReadBoardColumnsPageAsync(workspaceId, boardId, query, page, cancellationToken, account);
        public Task<PageDto<BoardColumnSummaryDto>> ReadBoardColumnsPageAsync(int workspaceId, int boardId,
            TaskSearchOptions query, PageRequest page, CancellationToken cancellationToken, ClientBillingAccountContext account)
        {
            Calls++;
            var first = page.Cursor is null;
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>([new(first ? 1 : 2, 7, first ? "First" : "Next", first ? "FIRST" : "NEXT",
                first ? 0 : 1, 0, 260, "", false, false, false, 0)], first ? "next" : null, first ? "1" : NextVersion, first ? 2 : null));
        }
        public Task<bool> SupportsTaskPagesAsync(int workspaceId, CancellationToken cancellationToken, ClientBillingAccountContext account) => throw new NotSupportedException();
        public Task<PageDto<TaskSummaryDto>> ReadTasksPageAsync(int workspaceId, TaskSearchOptions query, PageRequest page, CancellationToken cancellationToken, ClientBillingAccountContext account) => throw new NotSupportedException();
        public Task<TaskMetadataDto> ReadTaskMetadataAsync(int workspaceId, int taskId, CancellationToken cancellationToken, ClientBillingAccountContext account) => throw new NotSupportedException();
    }
}
