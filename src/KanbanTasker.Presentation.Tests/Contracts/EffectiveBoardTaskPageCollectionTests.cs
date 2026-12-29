using KanbanTasker.Presentation.Paging;
using KanbanTasker.Api.Client;
using System.Net;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class EffectiveBoardTaskPageCollectionTests
{
    [Fact]
    public async Task VisitedTaskWindowsPlateauAndDeferredReturnSeeksRealBookmark()
    {
        var visible = 1;
        var bookmarks = new Dictionary<string, BoardTaskWindowBookmark>();
        var reader = WarmReader();
        using var state = new BoardTaskPageCollection();
        state.Reset(reader, 4, 7, new() { BoardId = 7 }, new(1, 2), () => true,
            taskBookmark: identity => bookmarks.GetValueOrDefault(identity), protectTaskWindow: header => header.Id == visible);
        await state.LoadColumnsAsync();
        foreach (var column in state.Columns.ToArray())
        {
            visible = column.Summary.Id;
            for (var page = 0; page < 6; page++) await column.Tasks.LoadMoreAsync();
            bookmarks[BoardTaskPageCollection.ColumnIdentity(column.Summary)] = new(column.Tasks.Items[200].Id, new HashSet<int>());
            Assert.InRange(state.WarmTaskWindowCount, 1, BoardTaskPageCollection.MaximumWarmTaskWindows);
            Assert.InRange(state.RetainedTaskCount, 1, 2400);
        }
        var first = state.Columns[0];
        Assert.Empty(first.Tasks.Items);
        Assert.Null(first.Tasks.CollectionVersion);
        visible = first.Summary.Id;
        var before = reader.TaskQueries.Count;
        await first.Tasks.LoadMoreAsync();
        Assert.Equal(before + 1, reader.TaskQueries.Count);
        Assert.Equal(100201, reader.TaskQueries.Last().AnchorTaskId);
        Assert.Equal(100201, first.Tasks.Items[0].Id);
        Assert.True(first.NeedsViewportRestore);
        Assert.Equal(0, state.ProtectedTaskWindowOverflow);
        Assert.Equal(0, state.InFlightTaskReadCount);
    }

    [Fact]
    public async Task InteractionEditorAndReceiptPinsAreAccountedInsteadOfSilentlyEvicted()
    {
        var pins = Enumerable.Range(1, 10).ToHashSet();
        var reader = WarmReader();
        using var state = new BoardTaskPageCollection();
        state.Reset(reader, 4, 7, new() { BoardId = 7 }, new(1, 2), () => true,
            protectTaskWindow: header => pins.Contains(header.Id));
        await state.LoadColumnsAsync();
        foreach (var column in state.Columns.Take(10)) await column.Tasks.LoadMoreAsync();
        Assert.Equal(10, state.WarmTaskWindowCount);
        Assert.Equal(10, state.ProtectedTaskWindowCount);
        Assert.Equal(2, state.ProtectedTaskWindowOverflow);
        Assert.All(state.Columns.Take(10), column => Assert.NotEmpty(column.Tasks.Items));
        pins.Clear();
        pins.Add(11);
        await state.Columns[10].Tasks.LoadMoreAsync();
        Assert.Equal(8, state.WarmTaskWindowCount);
        Assert.Equal(0, state.ProtectedTaskWindowOverflow);
    }

    [Fact]
    public async Task HeldTaskReadSurvivesCachePressureButCannotPublishAfterOwnerReplacement()
    {
        var held = new TaskCompletionSource<PageDto<TaskSummaryDto>>();
        var reader = WarmReader((query, page) => query.EffectiveColumnId == 1 && page.Cursor is not null ? held.Task : null);
        using var state = new BoardTaskPageCollection();
        state.Reset(reader, 4, 7, new() { BoardId = 7 }, new(1, 2), () => true);
        await state.LoadColumnsAsync();
        var original = state.Columns[0];
        await original.Tasks.LoadMoreAsync();
        var pending = original.Tasks.LoadMoreAsync();
        foreach (var column in state.Columns.Skip(1).ToArray()) await column.Tasks.LoadMoreAsync();
        Assert.True(original.Tasks.IsLoading);
        Assert.NotEmpty(original.Tasks.Items);
        Assert.Equal(1, state.InFlightTaskReadCount);
        state.Reset(reader, 4, 7, new() { BoardId = 7, Query = "new owner" }, new(1, 2), () => true);
        held.SetResult(TaskPage(1, 50));
        await pending;
        Assert.Empty(original.Tasks.Items);
        Assert.Empty(state.Columns);
        Assert.Equal(0, state.RetainedTaskCount);
        Assert.Equal(0, state.InFlightTaskReadCount);
    }

    [Fact]
    public async Task MissingEvictedBookmarkUsesAuthorizedHeaderAndKnownNeighborNotRowZero()
    {
        var visible = 1;
        var bookmarks = new Dictionary<string, BoardTaskWindowBookmark>();
        var reader = WarmReader((query, _) => query.AnchorTaskId == 100201
            ? Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException(HttpStatusCode.NotFound, "Missing", "paging_resource_not_found")) : null);
        using var state = new BoardTaskPageCollection();
        state.Reset(reader, 4, 7, new() { BoardId = 7 }, new(1, 2), () => true,
            taskBookmark: identity => bookmarks.GetValueOrDefault(identity), protectTaskWindow: header => header.Id == visible);
        await state.LoadColumnsAsync();
        var first = state.Columns[0];
        for (var page = 0; page < 6; page++) await first.Tasks.LoadMoreAsync();
        bookmarks[BoardTaskPageCollection.ColumnIdentity(first.Summary)] = new(100201, new HashSet<int>());
        foreach (var column in state.Columns.Skip(1).Take(10))
        {
            visible = column.Summary.Id;
            await column.Tasks.LoadMoreAsync();
        }
        Assert.Empty(first.Tasks.Items);
        visible = 1;
        var before = reader.TaskQueries.Count;
        await first.Tasks.LoadMoreAsync();
        Assert.Equal(new int?[] { 100201, 100202 }, reader.TaskQueries.Skip(before).Select(query => query.AnchorTaskId));
        Assert.Equal(100202, first.Tasks.Items[0].Id);
        Assert.False(first.Tasks.HasError);
        Assert.Equal(0, reader.LegacyHeaderReads);
    }

    private static Reader WarmReader(Func<TaskSearchOptions, PageRequest, Task<PageDto<TaskSummaryDto>>?>? intercept = null) =>
        new() { HeaderCount = 20, TaskReadWithPage = (query, page) => intercept?.Invoke(query, page)
            ?? Task.FromResult(TaskPage(query.EffectiveColumnId!.Value, page.Cursor is not null ? int.Parse(page.Cursor)
                : query.AnchorTaskId is { } anchor ? anchor - query.EffectiveColumnId.Value * 100000 - 1 : 0)) };

    private static PageDto<TaskSummaryDto> TaskPage(int column, int offset) => new(
        Enumerable.Range(offset, 50).Select(row => new TaskSummaryDto(column * 100000 + row + 1, 7, "Title", "",
            "Same", row + 1, "None", "", false, false, null, null, null, null, null, null, null,
            0, 0, 0, 0, "None", "", 1, "", null, [])).ToArray(), (offset + 50).ToString(), "v1", 1000);

    [Fact]
    public async Task DuplicateNamesHaveDistinctTypedOwnersAndKeepRawMembership()
    {
        var reader = new Reader();
        using var state = Create(reader);
        await state.LoadColumnsAsync();
        Assert.Equal(1, state.FirstConfiguredColumnId);
        Assert.Equal(new[] { 1, 2 }, state.Columns.Select(column => column.Summary.Id));
        await Task.WhenAll(state.Columns.Select(column => column.Tasks.LoadMoreAsync()));
        Assert.Equal(new int?[] { 1, 2 }, reader.TaskQueries.Select(query => query.EffectiveColumnId));
        Assert.All(reader.TaskQueries, query => Assert.Null(query.ColumnGroup));
        Assert.Equal("unmapped", state.Columns[0].Tasks.Items[0].Category);
        Assert.Equal("Same", state.Columns[1].Tasks.Items[0].Category);
        await state.ReadMoveDestinationAsync(state.Columns[1], null, default);
        Assert.Equal(2, reader.TaskQueries.Last().EffectiveColumnId);
        Assert.Equal(0, reader.LegacyHeaderReads);
    }

    [Fact]
    public async Task NoConfiguredHeadersStillExposeBoardFilteredCanonicalTasks()
    {
        var reader = new Reader { NoHeaders = true };
        using var state = Create(reader);
        await state.LoadColumnsAsync();
        Assert.True(state.HasUnassignedTasks);
        Assert.Empty(state.Catalog.Items);
        Assert.Equal(0, state.Catalog.TotalCount);
        var unassigned = Assert.Single(state.Columns);
        Assert.Equal(0, unassigned.Summary.Id);
        Assert.Equal(1, unassigned.Summary.TaskCount);
        await unassigned.Tasks.LoadMoreAsync();
        Assert.Equal("unmapped", Assert.Single(unassigned.Tasks.Items).Category);
        Assert.Null(Assert.Single(reader.TaskQueries).EffectiveColumnId);
        Assert.Null(reader.TaskQueries[0].ColumnGroup);
        Assert.Equal(7, reader.TaskQueries[0].BoardId);
    }

    [Fact]
    public async Task MissingTrueFirstIdentityFailsClosedWithoutLegacyRead()
    {
        var reader = new Reader { MissingFirst = true };
        using var state = Create(reader);
        await state.LoadColumnsAsync();
        Assert.True(state.Catalog.HasError);
        Assert.Empty(state.Columns);
        Assert.Equal(0, reader.LegacyHeaderReads);
        Assert.Empty(reader.TaskQueries);
    }

    private static BoardTaskPageCollection Create(Reader reader)
    {
        var state = new BoardTaskPageCollection();
        state.Reset(reader, 4, 7, new() { BoardId = 7 }, new(1, 2), () => true);
        return state;
    }

    [Fact]
    public async Task HeaderEvictionDisposesOnlyEvictedTaskOwnersBeforeLateFailure()
    {
        var held = new TaskCompletionSource<PageDto<TaskSummaryDto>>();
        var reader = new Reader { HeaderCount = 500, TaskRead = query => query.EffectiveColumnId == 1 ? held.Task
            : Task.FromResult(new PageDto<TaskSummaryDto>([], null, "v1", 0)) };
        BoardColumnWindowBookmark bookmark = new(1, new HashSet<int>());
        using var state = new BoardTaskPageCollection();
        state.Reset(reader, 4, 7, new() { BoardId = 7 }, new(1, 2), () => true, columnBookmark: () => bookmark);
        var failures = new List<BoardTaskReadFailure>();
        state.TaskReadFailed += (_, failure) => failures.Add(failure);
        await state.LoadColumnsAsync();
        var evicted = state.Columns[0];
        var childRead = evicted.Tasks.LoadMoreAsync();
        await state.LoadColumnsAsync();
        var retained = state.Columns[99];
        bookmark = new(90, new HashSet<int>());
        await state.LoadColumnsAsync();
        Assert.Equal(100, state.Columns.Count);
        Assert.DoesNotContain(evicted, state.Columns);
        Assert.Contains(retained, state.Columns);
        held.SetException(new HttpRequestException("private old owner payload"));
        await childRead;
        Assert.Empty(failures);
        Assert.Empty(evicted.Tasks.Items);
        Assert.False(evicted.Tasks.CanLoadMore);
    }

    private sealed class Reader : IClientBoardTaskPageReader, IClientEffectiveBoardPageReader
    {
        public bool NoHeaders { get; init; }
        public bool MissingFirst { get; init; }
        public int HeaderCount { get; init; } = 2;
        public Func<TaskSearchOptions, Task<PageDto<TaskSummaryDto>>>? TaskRead { get; init; }
        public Func<TaskSearchOptions, PageRequest, Task<PageDto<TaskSummaryDto>>>? TaskReadWithPage { get; init; }
        public int LegacyHeaderReads;
        public List<TaskSearchOptions> TaskQueries { get; } = [];
        public Task<bool> SupportsTaskPagesAsync(int workspaceId, CancellationToken token, ClientBillingAccountContext account) => Task.FromResult(true);
        public Task<TaskMetadataDto> ReadTaskMetadataAsync(int workspaceId, int taskId, CancellationToken token, ClientBillingAccountContext account) => throw new NotSupportedException();
        public Task<PageDto<BoardColumnSummaryDto>> ReadBoardColumnsPageAsync(int workspaceId, int boardId, TaskSearchOptions query,
            PageRequest page, CancellationToken token, ClientBillingAccountContext account)
        {
            LegacyHeaderReads++;
            throw new InvalidOperationException("A cloud header must not use the legacy group endpoint.");
        }
        public Task<PageDto<BoardColumnSummaryDto>> ReadEffectiveBoardColumnsPageAsync(int workspaceId, int boardId,
            TaskSearchOptions query, PageRequest page, int? anchorColumnId, int? beforeColumnId, CancellationToken token,
            ClientBillingAccountContext account)
        {
            var offset = page.Cursor is null ? (anchorColumnId ?? 1) - 1 : int.Parse(page.Cursor);
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>(NoHeaders ? [] :
                Enumerable.Range(1, HeaderCount).Skip(offset).Take(page.PageSize).Select(id => new BoardColumnSummaryDto(id, boardId, "Same", "", id, 0, 300, "", false, false, false, 1)
                    { DefaultCategory = "Same", FirstConfiguredColumnId = MissingFirst ? null : 1 }).ToArray(),
                !NoHeaders && offset + page.PageSize < HeaderCount ? (offset + page.PageSize).ToString() : null,
                "v1", NoHeaders ? 0 : HeaderCount) { BoardColumnCounts = new(NoHeaders ? 1 : HeaderCount), IsAnchoredWindow = anchorColumnId is not null });
        }
        public Task<PageDto<TaskSummaryDto>> ReadTasksPageAsync(int workspaceId, TaskSearchOptions query, PageRequest page,
            CancellationToken token, ClientBillingAccountContext account)
        {
            TaskQueries.Add(query);
            if (TaskReadWithPage is not null) return TaskReadWithPage(query, page);
            if (TaskRead is not null) return TaskRead(query);
            return Task.FromResult(new PageDto<TaskSummaryDto>([new(query.EffectiveColumnId ?? 1, 7, "Title", "",
                query.EffectiveColumnId is 2 ? "Same" : "unmapped", 1024, "None", "", false, false,
                null, null, null, null, null, null, null, 0, 0, 0, 0, "None", "", 1, "", null, [])], null, "v1", 1));
        }
    }
}
