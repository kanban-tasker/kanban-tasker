using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Api.Client;
using System.Net;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class BoardColumnWindowCollectionTests
{
    [Fact]
    public async Task ForwardEndSuffixIsIncompleteUntilReverseReadReachesCollectionOrigin()
    {
        using var window = new BoardColumnWindowCollection();
        window.ResetBounded((query, _) =>
        {
            Assert.Null(query.Cursor);
            var first = query.BeforeColumnId.HasValue ? 1 : 51;
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>(Enumerable.Range(first, 50).Select(Column).ToArray(),
                null, "v1", 100, IsAnchoredWindow: true));
        }, () => true, () => new(80, new HashSet<int>()), anchor: 51);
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
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingInclusiveOrBeforeSeekRebasesThroughOneBoundedAuthorityPage(bool preceding)
    {
        var reads = new List<BoardColumnWindowRead>();
        using var window = new BoardColumnWindowCollection();
        window.ResetBounded((query, _) =>
        {
            reads.Add(query);
            if (query.AnchorColumnId.HasValue && (!preceding || reads.Count > 1) || query.BeforeColumnId.HasValue)
                throw new KanbanApiException(HttpStatusCode.NotFound, "Missing seek", "paging_resource_not_found");
            var anchored = query.AnchorColumnId.HasValue;
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>(Enumerable.Range(anchored ? 120 : 1, 50).Select(Column).ToArray(),
                "next", anchored ? "v1" : "v2", 1000, IsAnchoredWindow: anchored));
        }, () => true, () => new(120, new HashSet<int>()), anchor: 120);
        await window.LoadMoreAsync();
        if (preceding) await window.LoadPreviousAsync();
        Assert.Equal(preceding ? 3 : 2, reads.Count);
        Assert.Null(reads[^1].AnchorColumnId);
        Assert.Null(reads[^1].BeforeColumnId);
        Assert.Null(reads[^1].Cursor);
        Assert.Equal(50, window.Items.Count);
        Assert.Equal(1, window.Items[0].Id);
        Assert.Equal("v2", window.CollectionVersion);
        Assert.False(window.IsAccessDenied);
        Assert.False(window.HasError);
        Assert.False(window.HasEarlierResults);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.Forbidden, true)]
    public async Task MissingSeekAuthorityFailurePreservesOldRowsUnlessItProvesRealDenial(HttpStatusCode authorityStatus, bool denied)
    {
        var reads = 0;
        using var window = new BoardColumnWindowCollection();
        window.ResetBounded((query, _) =>
        {
            reads++;
            if (reads == 1) return Task.FromResult(new PageDto<BoardColumnSummaryDto>([Column(120)], null, "v1", 1000, IsAnchoredWindow: true));
            throw new KanbanApiException(query.BeforeColumnId.HasValue ? HttpStatusCode.NotFound : authorityStatus,
                "Unavailable", "paging_resource_not_found");
        }, () => true, () => new(120, new HashSet<int>()), anchor: 120);
        await window.LoadMoreAsync();
        await window.LoadPreviousAsync();
        Assert.Equal(3, reads);
        Assert.Equal(denied, window.IsAccessDenied);
        Assert.True(window.HasError);
        if (denied) Assert.Empty(window.Items);
        else { Assert.Equal(120, Assert.Single(window.Items).Id); Assert.Equal("v1", window.CollectionVersion); }
    }

    [Theory]
    [InlineData("ascending")]
    [InlineData("descending")]
    [InlineData("permuted")]
    public async Task TenThousandHeadersRemainReachableBothWaysWithoutRetainingTheCatalog(string order)
    {
        var ids = Enumerable.Range(1, 10_000).ToArray();
        if (order == "descending") Array.Reverse(ids);
        if (order == "permuted") ids = ids.OrderBy(id => (long)id * 7919 % 10007).ToArray();
        BoardColumnWindowBookmark? bookmark = null;
        using var window = new BoardColumnWindowCollection();
        var reads = 0;
        window.ResetBounded((query, _) =>
        {
            reads++;
            Assert.False(query.AnchorColumnId.HasValue && query.BeforeColumnId.HasValue);
            var boundary = query.BeforeColumnId is { } before ? Array.IndexOf(ids, before) : ids.Length;
            var offset = query.BeforeColumnId.HasValue ? Math.Max(0, boundary - 50)
                : query.Cursor is { } cursor ? int.Parse(cursor.Split(':')[1])
                : query.AnchorColumnId is { } anchor ? Array.IndexOf(ids, anchor) : 0;
            var rows = ids.Skip(offset).Take(query.BeforeColumnId.HasValue ? boundary - offset : 50).Select(Column).ToArray();
            var next = query.BeforeColumnId.HasValue ? offset > 0 ? $"before:{offset}" : null
                : offset + rows.Length < ids.Length ? $"forward:{offset + rows.Length}" : null;
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>(rows, next, "v1", ids.Length,
                IsAnchoredWindow: query.AnchorColumnId.HasValue || query.BeforeColumnId.HasValue));
        }, () => true, () => bookmark);
        var seen = new HashSet<int>();
        var operations = 0;
        while (window.CanLoadMore && operations++ < 500)
        {
            bookmark = new(window.Items.ElementAtOrDefault(Math.Max(0, window.Items.Count - 8))?.Id, new HashSet<int>());
            await window.LoadMoreAsync();
            Assert.False(window.HasError, window.Error);
            Assert.InRange(window.Items.Count, 1, 100);
            Assert.Equal(ids.Where(id => window.Items.Any(row => row.Id == id)), window.Items.Select(row => row.Id));
            foreach (var row in window.Items) seen.Add(row.Id);
        }
        Assert.False(window.HasMore);
        Assert.Equal(10_000, seen.Count);
        while (window.CanLoadPrevious && operations++ < 1000)
        {
            bookmark = new(window.Items[0].Id, new HashSet<int>());
            await window.LoadPreviousAsync();
            Assert.False(window.HasError, window.Error);
            Assert.InRange(window.Items.Count, 1, 100);
        }
        Assert.False(window.HasEarlierResults);
        Assert.Equal(ids[0], window.Items[0].Id);
        bookmark = new(window.Items[^8].Id, new HashSet<int>());
        await window.LoadMoreAsync();
        Assert.False(window.HasError, window.Error);
        Assert.Equal(100, window.Items.Count);
        Assert.InRange(reads, 1, 500);
    }

    [Fact]
    public async Task MissingViewportAndPinnedHeaderPreventEvictionBeforeDispatch()
    {
        var reads = 0;
        BoardColumnWindowBookmark? bookmark = null;
        using var window = new BoardColumnWindowCollection();
        window.ResetBounded((query, _) =>
        {
            reads++;
            var offset = query.Cursor is null ? 0 : int.Parse(query.Cursor);
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>(Enumerable.Range(offset + 1, 50).Select(Column).ToArray(),
                (offset + 50).ToString(), "v1", 1000));
        }, () => true, () => bookmark);
        for (var index = 0; index < 5; index++) await window.LoadMoreAsync();
        Assert.Equal(2, reads);
        bookmark = new(90, new HashSet<int> { 1 });
        await window.LoadMoreAsync();
        Assert.Equal(2, reads);
        Assert.Equal(1, window.Items[0].Id);
    }

    [Fact]
    public async Task HeldReadRechecksChangedPinsBeforeCommitting()
    {
        var held = new TaskCompletionSource<PageDto<BoardColumnSummaryDto>>();
        BoardColumnWindowBookmark bookmark = new(90, new HashSet<int>());
        using var window = new BoardColumnWindowCollection();
        window.ResetBounded((query, _) => query.Cursor == "100" ? held.Task
            : Task.FromResult(new PageDto<BoardColumnSummaryDto>(Enumerable.Range(query.Cursor is null ? 1 : 51, 50).Select(Column).ToArray(),
                query.Cursor is null ? "50" : "100", "v1", 1000)), () => true, () => bookmark);
        await window.LoadMoreAsync();
        await window.LoadMoreAsync();
        var read = window.LoadMoreAsync();
        bookmark = new(1, new HashSet<int> { 1, 100 });
        held.SetResult(new(Enumerable.Range(101, 50).Select(Column).ToArray(), "150", "v1", 1000));
        await read;
        Assert.Equal(1, window.Items[0].Id);
        Assert.Equal(100, window.Items.Count);
        Assert.False(window.HasError);
    }

    [Fact]
    public async Task LateResetFailureCannotPublishOrEraseNewOwnerWindow()
    {
        var held = new TaskCompletionSource<PageDto<BoardColumnSummaryDto>>();
        using var window = new BoardColumnWindowCollection();
        window.ResetBounded((_, _) => held.Task, () => true, () => null);
        var oldRead = window.LoadMoreAsync();
        window.ResetBounded((_, _) => Task.FromResult(new PageDto<BoardColumnSummaryDto>([Column(7)], null, "new", 1)),
            () => true, () => null);
        await window.LoadMoreAsync();
        held.SetException(new HttpRequestException("Old owner"));
        await oldRead;
        Assert.Equal(7, Assert.Single(window.Items).Id);
        Assert.Equal("new", window.CollectionVersion);
        Assert.False(window.HasError);
    }

    private static BoardColumnSummaryDto Column(int id) => new(id, 7, "Same name", "", id, 0, 300, "",
        false, false, false, 0) { DefaultCategory = "Same name" };
}
