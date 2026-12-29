using System.Collections.Specialized;
using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class BoardTaskWindowCollectionTests
{
    [Fact]
    public async Task MixedReceiptReconciliationPreservesIdentityReferencesAndGranularNotifications()
    {
        var original = Enumerable.Range(1, 4).Select(Row).ToArray();
        using var window = new BoardTaskWindowCollection();
        window.Reset((_, _) => Task.FromResult(new PageDto<TaskSummaryDto>(original, null, "v1", 4)),
            () => true, () => null);
        await window.LoadMoreAsync();
        var changes = new List<(NotifyCollectionChangedAction Action, int OldIndex, int NewIndex)>();
        window.Items.CollectionChanged += (_, change) => changes.Add((change.Action, change.OldStartingIndex, change.NewStartingIndex));
        var replacement = original[2] with { Title = "Changed task" };
        var inserted = Row(5);
        var equalCopy = original[1] with { };

        window.ApplyReceiptProjection([replacement, original[0], inserted, equalCopy], 0, false, false);

        Assert.Equal(new[] { 3, 1, 5, 2 }, window.Items.Select(row => row.Id));
        Assert.Same(replacement, window.Items[0]);
        Assert.Same(original[0], window.Items[1]);
        Assert.Same(inserted, window.Items[2]);
        Assert.Same(equalCopy, window.Items[3]);
        Assert.Equal(new[]
        {
            (NotifyCollectionChangedAction.Remove, 3, -1),
            (NotifyCollectionChangedAction.Move, 2, 0),
            (NotifyCollectionChangedAction.Replace, 0, 0),
            (NotifyCollectionChangedAction.Add, -1, 2),
            (NotifyCollectionChangedAction.Replace, 3, 3)
        }, changes);
        changes.Clear();
        window.ApplyReceiptProjection(window.Items.ToArray(), 0, false, false);
        Assert.Empty(changes);
        Assert.Same(equalCopy, window.Items[3]);
        Assert.Equal("v1", window.CollectionVersion);
    }

    [Fact]
    public void SynchronouslyCompletedFullWindowRefreshDoesNotAllocatePerRowCollectionCopies()
    {
        var rows = Enumerable.Range(1, BoardTaskWindowCollection.MaximumRetainedTasks).Select(Row).ToArray();
        var pages = Enumerable.Range(0, 6).Select(index => Task.FromResult(new PageDto<TaskSummaryDto>(
            rows.Skip(index * 50).Take(50).ToArray(), index == 5 ? null : (index + 1).ToString(), "v1", rows.Length))).ToArray();
        using var window = new BoardTaskWindowCollection();
        window.Reset((query, _) => pages[query.Cursor is null ? 0 : int.Parse(query.Cursor)],
            () => true, () => null, retainedCount: rows.Length);
        CompleteSynchronously(window.LoadMoreAsync());
        for (var index = 0; index < 3; index++) CompleteSynchronously(window.RefreshAsync());

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < 4; index++) CompleteSynchronously(window.RefreshAsync());
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        // Four bounded reads include validation and projection allocations. The old
        // per-row ToList copies alone exceed 2 MiB, independently of network or timing.
        Assert.True(allocated < 512 * 1024, $"Four synchronous refreshes allocated {allocated:N0} bytes.");
        Assert.Equal(rows.Length, window.Items.Count);
        for (var index = 0; index < rows.Length; index++) Assert.Same(rows[index], window.Items[index]);
        Assert.False(window.HasError);
    }

    private static void CompleteSynchronously(Task read)
    {
        Assert.True(read.IsCompletedSuccessfully);
        read.GetAwaiter().GetResult();
    }

    [Fact]
    public async Task ForwardEndSuffixIsIncompleteUntilReverseReadReachesCollectionOrigin()
    {
        using var window = new BoardTaskWindowCollection();
        window.Reset((query, _) =>
        {
            Assert.Null(query.Cursor);
            var first = query.BeforeTaskId.HasValue ? 1 : 51;
            return Task.FromResult(new PageDto<TaskSummaryDto>(Enumerable.Range(first, 50).Select(Row).ToArray(),
                null, "v1", 100, IsAnchoredWindow: true));
        }, () => true, () => new(80, new HashSet<int>()), origin: 51);
        await window.LoadMoreAsync();
        Assert.False(window.HasMore);
        Assert.True(window.HasEarlierResults);
        Assert.False(window.IsComplete);
        Assert.Equal(50, window.Items.Count);

        await window.LoadPreviousAsync();
        Assert.False(window.HasMore);
        Assert.False(window.HasEarlierResults);
        Assert.True(window.IsComplete);
        Assert.Equal(Enumerable.Range(1, 100), window.Items.Select(row => row.Id));
    }

    [Theory]
    [InlineData("ascending")]
    [InlineData("descending")]
    [InlineData("permuted")]
    public async Task TenThousandRowsRemainReachableInServerOrderBothWays(string order)
    {
        var ids = Enumerable.Range(1, 10_000).ToArray();
        if (order == "descending") Array.Reverse(ids);
        if (order == "permuted") ids = ids.OrderBy(id => (long)id * 7919 % 10007).ToArray();
        var reads = 0;
        BoardTaskWindowBookmark? bookmark = null;
        using var window = new BoardTaskWindowCollection();
        window.Reset((query, _) =>
        {
            reads++;
            Assert.False(query.BeforeTaskId.HasValue && query.AnchorTaskId.HasValue);
            var boundary = query.BeforeTaskId is { } before ? Array.IndexOf(ids, before) : ids.Length;
            var offset = query.BeforeTaskId.HasValue ? Math.Max(0, boundary - 50)
                : query.Cursor is { } cursor ? int.Parse(cursor.Split(':')[1])
                : query.AnchorTaskId is { } anchor ? Array.IndexOf(ids, anchor) : 0;
            var rows = ids.Skip(offset).Take(query.BeforeTaskId.HasValue ? boundary - offset : 50).Select(Row).ToArray();
            var next = query.BeforeTaskId.HasValue ? offset > 0 ? $"before:{offset}" : null
                : offset + rows.Length < ids.Length ? $"forward:{offset + rows.Length}" : null;
            return Task.FromResult(new PageDto<TaskSummaryDto>(rows, next, "v1", ids.Length,
                IsAnchoredWindow: query.AnchorTaskId.HasValue || query.BeforeTaskId.HasValue));
        }, () => true, () => bookmark);
        var seen = new HashSet<int>();
        var operations = 0;
        while (window.CanLoadMore && operations++ < 500)
        {
            bookmark = new(window.Items.ElementAtOrDefault(Math.Max(0, window.Items.Count - 12))?.Id, new HashSet<int>());
            await window.LoadMoreAsync();
            Assert.False(window.HasError);
            Assert.InRange(window.Items.Count, 1, 300);
            Assert.Equal(window.Items.Select(row => row.Id), ids.Where(id => window.Items.Any(row => row.Id == id)));
            foreach (var row in window.Items) seen.Add(row.Id);
        }
        Assert.False(window.HasMore);
        Assert.Equal(10_000, seen.Count);
        while (window.CanLoadPrevious && operations++ < 1000)
        {
            bookmark = new(window.Items[0].Id, new HashSet<int>());
            await window.LoadPreviousAsync();
            Assert.False(window.HasError);
            Assert.InRange(window.Items.Count, 1, 300);
        }
        Assert.False(window.HasEarlierResults);
        Assert.Equal(ids[0], window.Items[0].Id);
        Assert.True(reads < 500);
        // Reversing after tail eviction must remint from a real inclusive tail, not a made-up cursor.
        bookmark = new(window.Items[^10].Id, new HashSet<int>());
        await window.LoadMoreAsync();
        Assert.False(window.HasError);
        Assert.Equal(300, window.Items.Count);
    }

    [Fact]
    public async Task MissingViewportAndPinnedHeadCannotCauseEvictionOrDrain()
    {
        var reads = 0;
        BoardTaskWindowBookmark? bookmark = null;
        using var window = new BoardTaskWindowCollection();
        window.Reset((query, _) =>
        {
            reads++;
            var offset = query.Cursor is null ? 0 : int.Parse(query.Cursor);
            return Task.FromResult(new PageDto<TaskSummaryDto>(Enumerable.Range(offset + 1, 50).Select(Row).ToArray(),
                (offset + 50).ToString(), "v1", 1000));
        }, () => true, () => bookmark);
        for (var index = 0; index < 12; index++) await window.LoadMoreAsync();
        Assert.Equal(6, reads);
        Assert.Equal(300, window.Items.Count);
        bookmark = new(290, new HashSet<int> { 1 });
        await window.LoadMoreAsync();
        Assert.Equal(6, reads);
        Assert.Equal(1, window.Items[0].Id);
    }

    [Fact]
    public async Task HeldReadRechecksLatestViewportAndPinsBeforePublication()
    {
        var held = new TaskCompletionSource<PageDto<TaskSummaryDto>>();
        BoardTaskWindowBookmark? bookmark = new(290, new HashSet<int>());
        using var window = new BoardTaskWindowCollection();
        window.Reset((query, _) => query.Cursor == "300" ? held.Task : Task.FromResult(new PageDto<TaskSummaryDto>(
            Enumerable.Range(query.Cursor is null ? 1 : int.Parse(query.Cursor) + 1, 50).Select(Row).ToArray(),
            (query.Cursor is null ? 50 : int.Parse(query.Cursor) + 50).ToString(), "v1", 1000)),
            () => true, () => bookmark);
        for (var index = 0; index < 6; index++) await window.LoadMoreAsync();
        var read = window.LoadMoreAsync();
        bookmark = new(20, new HashSet<int> { 1 });
        held.SetResult(new(Enumerable.Range(301, 50).Select(Row).ToArray(), "350", "v1", 1000));
        await read;
        Assert.Equal(1, window.Items[0].Id);
        Assert.Contains(window.Items, row => row.Id == 20);
        Assert.Equal(300, window.Items.Count);
        Assert.True(window.HasMore);
        Assert.False(window.HasError);
    }

    [Fact]
    public async Task DenialAndLateDisposedReadNeverPublishProtectedRows()
    {
        var held = new TaskCompletionSource<PageDto<TaskSummaryDto>>();
        var current = true;
        using var window = new BoardTaskWindowCollection();
        window.Reset((_, _) => held.Task, () => current, () => null);
        var read = window.LoadMoreAsync();
        current = false;
        held.SetResult(new([Row(1)], null, "v1", 1));
        await read;
        Assert.Empty(window.Items);
        window.Reset((_, _) => Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException(HttpStatusCode.Forbidden, "Denied", "forbidden")),
            () => true, () => null);
        await window.LoadMoreAsync();
        Assert.True(window.IsAccessDenied);
        Assert.Empty(window.Items);
        window.Dispose();
        await window.LoadMoreAsync();
        Assert.Empty(window.Items);
    }

    private static TaskSummaryDto Row(int id) => new(id, 7, $"Task{id}", "Preview", "Open", id, "None", "", false, false,
        null, null, null, null, null, null, null, 0, 0, 0, 0, "None", "", 1, "", null, []);

    [Fact]
    public async Task ReceiptProjectionFencesLateReadWithoutChangingServerRevision()
    {
        var held = new TaskCompletionSource<PageDto<TaskSummaryDto>>();
        var calls = new List<BoardTaskWindowRead>();
        using var window = new BoardTaskWindowCollection();
        window.Reset((query, _) =>
        {
            calls.Add(query);
            if (query.Cursor == "next") return held.Task;
            return Task.FromResult(new PageDto<TaskSummaryDto>(Enumerable.Range(1, 50).Select(Row).ToArray(), "next", "v1", 1000));
        }, () => true, () => new(1, new HashSet<int>()));
        await window.LoadMoreAsync();
        var reading = window.LoadMoreAsync();
        var projection = window.PrepareReceiptProjection(window.Items.Skip(1).ToArray());
        Assert.NotNull(projection);
        window.ApplyReceiptProjection(projection, -1, false, false);
        held.SetResult(new(Enumerable.Range(51, 50).Select(Row).ToArray(), "late", "v1", 1000));
        await reading;
        Assert.Equal(49, window.Items.Count);
        Assert.DoesNotContain(window.Items, row => row.Id == 1 || row.Id >= 51);
        Assert.Equal("v1", window.CollectionVersion);
        Assert.Equal(999, window.TotalCount);
        Assert.False(window.IsLoading);
        Assert.False(window.HasError);
        Assert.Equal("next", calls[1].Cursor);
    }

    [Fact]
    public async Task ReceiptTailEvictionRemainsReachableEvenWhenOldWindowWasComplete()
    {
        BoardTaskWindowBookmark bookmark = new(1, new HashSet<int>());
        BoardTaskWindowRead? lastRead = null;
        using var window = new BoardTaskWindowCollection();
        window.Reset((query, _) =>
        {
            lastRead = query;
            var offset = query.Cursor is null ? 0 : int.Parse(query.Cursor);
            var rows = query.AnchorTaskId.HasValue ? new[] { Row(299), Row(300) }
                : Enumerable.Range(offset + 1, 50).Select(Row).ToArray();
            return Task.FromResult(new PageDto<TaskSummaryDto>(rows,
                query.AnchorTaskId.HasValue || offset + 50 == 300 ? null : (offset + 50).ToString(), "v1", 300,
                IsAnchoredWindow: query.AnchorTaskId.HasValue));
        }, () => true, () => bookmark);
        for (var index = 0; index < 6; index++) await window.LoadMoreAsync();
        Assert.True(window.IsComplete);
        var projection = window.PrepareReceiptProjection(new[] { Row(1000) }.Concat(window.Items).ToArray());
        Assert.NotNull(projection);
        Assert.Equal(300, projection.Count);
        window.ApplyReceiptProjection(projection, 1, false, true);
        Assert.True(window.HasMore);
        Assert.Equal(301, window.TotalCount);
        bookmark = new(290, new HashSet<int>());
        await window.LoadMoreAsync();
        Assert.Null(lastRead!.Cursor);
        Assert.Equal(299, lastRead.AnchorTaskId);
        Assert.Contains(window.Items, row => row.Id == 300);
        Assert.Equal(300, window.Items.Count);
        Assert.False(window.HasError);
        Assert.Equal("v1", window.CollectionVersion);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValidNewRevisionAfterProjectedMoveRequestsRecoveryInsteadOfGenericFailure(bool preceding)
    {
        var revision = "v1";
        BoardTaskWindowRead? lastRead = null;
        using var window = new BoardTaskWindowCollection();
        window.Reset((query, _) =>
        {
            lastRead = query;
            var rows = query.BeforeTaskId.HasValue
                ? Enumerable.Range(1, 50).Select(Row).ToArray()
                : query.AnchorTaskId.HasValue
                    ? Enumerable.Range(query.AnchorTaskId.Value, 50).Select(Row).ToArray()
                    : Enumerable.Range(51, 50).Select(Row).ToArray();
            return Task.FromResult(new PageDto<TaskSummaryDto>(rows, "next", revision, 1000,
                IsAnchoredWindow: query.AnchorTaskId.HasValue || query.BeforeTaskId.HasValue));
        }, () => true, () => null, origin: 51);
        await window.LoadMoreAsync();
        // An acknowledged move removes the tail locally; the receipt cannot mint v2.
        var projection = window.PrepareReceiptProjection(window.Items.Take(49).ToArray());
        Assert.NotNull(projection);
        window.ApplyReceiptProjection(projection, -1, false, false);
        var retained = window.Items.ToArray();
        revision = "v2";

        if (preceding) await window.LoadPreviousAsync();
        else await window.LoadMoreAsync();

        Assert.Equal(preceding ? 51 : (int?)null, lastRead!.BeforeTaskId);
        Assert.Equal(preceding ? (int?)null : 99, lastRead.AnchorTaskId);
        Assert.Null(lastRead.Cursor);
        Assert.Equal(retained, window.Items);
        Assert.Equal("v1", window.CollectionVersion);
        Assert.True(window.RequiresRefresh);
        Assert.Equal(HttpStatusCode.Conflict, window.ErrorStatusCode);
        Assert.Equal("These results changed. Refresh to see the latest items.", window.Error);
        Assert.False(window.CanLoadMore);
        Assert.False(window.CanLoadPrevious);
    }

    [Fact]
    public async Task ProjectedTailChangeAndReverseSeekKeepValidInclusiveContinuationReachable()
    {
        var ids = Enumerable.Range(1, 1000).ToList();
        BoardTaskWindowBookmark? bookmark = new(290, new HashSet<int>());
        using var window = new BoardTaskWindowCollection();
        window.Reset((query, _) =>
        {
            var boundary = query.BeforeTaskId is { } before ? ids.IndexOf(before) : ids.Count;
            var offset = query.BeforeTaskId.HasValue ? Math.Max(0, boundary - BoardTaskWindowCollection.PageSize)
                : query.Cursor is { } cursor ? ids.IndexOf(int.Parse(cursor)) + 1
                : query.AnchorTaskId is { } anchor ? ids.IndexOf(anchor) : 0;
            var rows = ids.Skip(offset).Take(query.BeforeTaskId.HasValue ? boundary - offset : BoardTaskWindowCollection.PageSize).Select(Row).ToArray();
            var next = query.BeforeTaskId.HasValue ? offset > 0 ? $"before:{rows[0].Id}" : null
                : offset + rows.Length < ids.Count ? rows[^1].Id.ToString() : null;
            return Task.FromResult(new PageDto<TaskSummaryDto>(rows, next, "v1", ids.Count,
                IsAnchoredWindow: query.AnchorTaskId.HasValue || query.BeforeTaskId.HasValue));
        }, () => true, () => bookmark);
        for (var index = 0; index < 7; index++) await window.LoadMoreAsync();
        // Exercise structural receipt continuation independently of revision recovery.
        var removed = window.Items[^1].Id;
        ids.Remove(removed);
        var projection = window.PrepareReceiptProjection(window.Items.Take(window.Items.Count - 1).ToArray());
        Assert.NotNull(projection);
        window.ApplyReceiptProjection(projection, -1, false, false);
        bookmark = new(window.Items[^10].Id, new HashSet<int>());
        await window.LoadMoreAsync();
        Assert.False(window.HasError);
        bookmark = new(window.Items[0].Id, new HashSet<int>());
        await window.LoadPreviousAsync();
        Assert.False(window.HasError);
        bookmark = new(window.Items[^10].Id, new HashSet<int>());
        await window.LoadMoreAsync();
        Assert.False(window.HasError);
        Assert.DoesNotContain(window.Items, row => row.Id == removed);
        Assert.Equal(window.Items.Count, window.Items.Select(row => row.Id).Distinct().Count());
        Assert.Equal(ids.Where(id => window.Items.Any(row => row.Id == id)), window.Items.Select(row => row.Id));
        Assert.InRange(window.Items.Count, 1, BoardTaskWindowCollection.MaximumRetainedTasks);
    }
}
