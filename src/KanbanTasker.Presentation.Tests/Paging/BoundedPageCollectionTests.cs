using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class BoundedPageCollectionTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task CompleteFirstWindowHasNoRoutinePagingStatus(int count)
    {
        using var pages = new BoundedPageCollection<int, int>(id => id);
        pages.Reset((_, _) => Task.FromResult(new PageDto<int>(Enumerable.Range(1, count).ToArray(), null, "v1", count)));
        await pages.LoadMoreAsync();
        Assert.False(pages.HasPagingStatus);
    }

    [Fact]
    public async Task LaterWindowsAndErrorsKeepTheirRecoveryControls()
    {
        using var pages = new BoundedPageCollection<int, int>(id => id);
        pages.Reset((cursor, _) => Task.FromResult(new PageDto<int>([cursor is null ? 1 : 2], cursor is null ? "next" : null, "v1", 2)));
        await pages.LoadMoreAsync();
        Assert.True(pages.HasPagingStatus);
        await pages.LoadMoreAsync();
        Assert.True(pages.HasPagingStatus);
        Assert.True(pages.CanLoadPrevious);
        pages.Reset((_, _) => throw new HttpRequestException("Unavailable"));
        await pages.LoadMoreAsync();
        Assert.True(pages.HasPagingStatus);
        Assert.True(pages.HasError);
    }

    [Fact]
    public async Task TraversesOverTwoHundredRowsInBothDirectionsWithoutRetainingOldRows()
    {
        using var pages = new BoundedPageCollection<int, int>(id => id);
        var observedMaximum = 0;
        pages.Items.CollectionChanged += (_, _) => observedMaximum = Math.Max(observedMaximum, pages.Items.Count);
        pages.Reset((cursor, _) => Task.FromResult(Window(cursor is null ? 0 : int.Parse(cursor))));
        for (var index = 0; index < 8; index++)
        {
            await pages.LoadMoreAsync();
            Assert.Equal(Enumerable.Range(index * 100 + 1, 100), pages.Items);
            Assert.Equal(800, pages.TotalCount);
            Assert.Equal(index + 1, pages.WindowNumber);
        }
        Assert.False(pages.CanLoadMore);
        Assert.True(pages.IsAtEndOfResults);
        Assert.False(pages.IsComplete);
        Assert.True(pages.CanLoadPrevious);
        for (var index = 6; index >= 0; index--)
        {
            await pages.LoadPreviousAsync();
            Assert.Equal(Enumerable.Range(index * 100 + 1, 100), pages.Items);
        }
        Assert.False(pages.CanLoadPrevious);
        Assert.Equal(100, observedMaximum);
    }

    [Fact]
    public async Task NavigationFailureKeepsExactWindowAndBookmarkForRetry()
    {
        using var pages = new BoundedPageCollection<int, int>(id => id);
        var fail = false;
        pages.Reset((cursor, _) => fail ? throw new HttpRequestException("private detail") : Task.FromResult(Window(cursor is null ? 0 : int.Parse(cursor))));
        await pages.LoadMoreAsync();
        fail = true;
        await pages.LoadMoreAsync();
        Assert.Equal(Enumerable.Range(1, 100), pages.Items);
        Assert.Equal(1, pages.WindowNumber);
        Assert.True(pages.HasError);
        Assert.DoesNotContain("private", pages.Error);
        fail = false;
        await pages.LoadMoreAsync();
        Assert.Equal(101, pages.Items[0]);
        Assert.False(pages.HasError);
    }

    [Theory]
    [InlineData(201, false)]
    [InlineData(20, true)]
    public async Task OversizedOrDuplicateModernResponseRequiresRefreshWithoutDroppingRows(int count, bool duplicates)
    {
        using var pages = new BoundedPageCollection<int, int>(id => id);
        pages.Reset((cursor, _) => Task.FromResult(cursor is null ? Window(0)
            : new PageDto<int>(duplicates ? Enumerable.Repeat(900, count).ToArray() : Enumerable.Range(900, count).ToArray(), null, "v1", 800)));
        await pages.LoadMoreAsync();
        await pages.LoadMoreAsync();
        Assert.Equal(Enumerable.Range(1, 100), pages.Items);
        Assert.True(pages.RequiresRefresh);
        Assert.False(pages.CanLoadMore);
        Assert.False(pages.CanLoadPrevious);
    }

    [Fact]
    public async Task LegacyCompleteResponseRemainsCompleteOverRetentionBound()
    {
        using var pages = new BoundedPageCollection<int, int>(id => id, page => page.CollectionVersion == "legacy");
        pages.Reset((_, _) => Task.FromResult(new PageDto<int>(Enumerable.Range(1, 500).ToArray(), null, "legacy", 500)));
        await pages.LoadMoreAsync();
        Assert.Equal(500, pages.Items.Count);
        Assert.True(pages.IsComplete);
        Assert.False(pages.CanLoadMore);
        Assert.False(pages.CanLoadPrevious);
    }

    [Fact]
    public async Task ChangedCursorRestartsOnceClearsOldBookmarksThenRequiresManualRefresh()
    {
        using var pages = new BoundedPageCollection<int, int>(id => id);
        var calls = 0;
        var revision = "v1";
        pages.Reset((cursor, _) =>
        {
            calls++;
            if (cursor is not null && revision != "v1") throw Changed();
            return Task.FromResult(Window(cursor is null ? 0 : int.Parse(cursor)) with { CollectionVersion = revision });
        });
        await pages.LoadMoreAsync();
        await pages.LoadMoreAsync();
        revision = "v2";
        await pages.LoadMoreAsync();
        Assert.Equal(1, pages.WindowNumber);
        Assert.False(pages.CanLoadPrevious);
        Assert.Equal("v2", pages.CollectionVersion);
        Assert.Equal(4, calls);
        await pages.LoadMoreAsync();
        Assert.True(pages.RequiresRefresh);
        Assert.Equal(5, calls);
        await pages.LoadMoreAsync();
        Assert.Equal(5, calls);
        await pages.RefreshAsync();
        Assert.False(pages.RequiresRefresh);
        Assert.Equal(6, calls);
    }

    [Fact]
    public async Task LateStaleOldOwnerCannotConsumeReplacementRefreshBudget()
    {
        using var pages = new BoundedPageCollection<int, int>(id => id);
        var old = new TaskCompletionSource<PageDto<int>>();
        var oldCalls = 0;
        pages.Reset((_, _) => { oldCalls++; return old.Task; });
        var abandoned = pages.LoadMoreAsync();
        var calls = 0;
        pages.Reset((_, _) => ++calls == 1 ? throw Changed() : Task.FromResult(Window(0)));
        old.SetException(Changed());
        await abandoned;
        await pages.LoadMoreAsync();
        Assert.Equal(1, oldCalls);
        Assert.Equal(2, calls);
        Assert.False(pages.RequiresRefresh);
        Assert.Equal(1, pages.Items[0]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.PaymentRequired)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task DenialClearsRowsCountsAndPreviousBookmarks(HttpStatusCode status)
    {
        using var pages = new BoundedPageCollection<int, int>(id => id);
        var denied = false;
        pages.Reset((cursor, _) => denied ? throw new KanbanApiException(status, "private") : Task.FromResult(Window(cursor is null ? 0 : int.Parse(cursor))));
        await pages.LoadMoreAsync();
        await pages.LoadMoreAsync();
        denied = true;
        await pages.LoadPreviousAsync();
        Assert.Empty(pages.Items);
        Assert.Null(pages.TotalCount);
        Assert.Null(pages.CollectionVersion);
        Assert.False(pages.CanLoadPrevious);
        Assert.True(pages.IsAccessDenied);
    }

    [Fact]
    public async Task RevisionMismatchCannotUseEarlierBookmarks()
    {
        using var pages = new BoundedPageCollection<int, int>(id => id);
        var revision = "v1";
        pages.Reset((cursor, _) => Task.FromResult(Window(cursor is null ? 0 : int.Parse(cursor)) with { CollectionVersion = revision }));
        await pages.LoadMoreAsync();
        await pages.LoadMoreAsync();
        revision = "v2";
        await pages.LoadPreviousAsync();
        Assert.Equal(2, pages.WindowNumber);
        Assert.Equal(101, pages.Items[0]);
        Assert.True(pages.RequiresRefresh);
        Assert.False(pages.CanLoadPrevious);
    }

    private static PageDto<int> Window(int index) => new(Enumerable.Range(index * 100 + 1, 100).ToArray(),
        index < 7 ? (index + 1).ToString() : null, "v1", index == 0 ? 800 : null);
    private static KanbanApiException Changed() => new(HttpStatusCode.Conflict, "Changed", "paging_collection_changed");

    [Fact]
    public async Task DeepTraversalBoundsCursorHistoryAndMakesEvictedEarlierWindowsExplicit()
    {
        using var pages = new BoundedPageCollection<int, int>(id => id);
        var calls = 0;
        pages.Reset((cursor, _) =>
        {
            calls++;
            var index = cursor is null ? 0 : int.Parse(cursor);
            return Task.FromResult(new PageDto<int>([index + 1], index < 149 ? (index + 1).ToString() : null, "v1", 150));
        });
        for (var index = 0; index < 150; index++) await pages.LoadMoreAsync();
        Assert.Equal(150, pages.WindowNumber);
        Assert.Equal(BoundedPageCollection<int, int>.MaximumRetainedBookmarks, pages.RetainedBookmarkCount);
        Assert.True(pages.HasEvictedEarlierBookmarks);
        Assert.Contains("Use Start to revisit earlier results", pages.NavigationStatus);
        Assert.True(pages.IsAtEndOfResults);
        Assert.False(pages.IsComplete);
        for (var index = 0; index < 127; index++) await pages.LoadPreviousAsync();
        Assert.Equal(23, pages.WindowNumber);
        Assert.False(pages.CanLoadPrevious);
        var priorCalls = calls;
        await pages.LoadPreviousAsync();
        Assert.Equal(priorCalls, calls);
        Assert.Equal(23, Assert.Single(pages.Items));
        await pages.RefreshAsync();
        Assert.Equal(1, pages.WindowNumber);
        Assert.Equal(1, pages.RetainedBookmarkCount);
        Assert.False(pages.HasEvictedEarlierBookmarks);
        Assert.Equal(1, Assert.Single(pages.Items));
    }

    [Fact]
    public async Task InvalidExpiredCursorRequiresManualRefreshWithoutAutomaticRetry()
    {
        using var pages = new BoundedPageCollection<int, int>(id => id);
        var calls = 0;
        pages.Reset((cursor, _) =>
        {
            calls++;
            return cursor is null ? Task.FromResult(Window(0))
                : throw new KanbanApiException(HttpStatusCode.BadRequest, "Unsupported", "paging_cursor_invalid");
        });
        await pages.LoadMoreAsync();
        await pages.LoadMoreAsync();
        Assert.Equal(2, calls);
        Assert.True(pages.RequiresRefresh);
        Assert.Equal(Enumerable.Range(1, 100), pages.Items);
        Assert.False(pages.CanLoadMore);
        await pages.LoadMoreAsync();
        Assert.Equal(2, calls);
        await pages.RefreshAsync();
        Assert.Equal(3, calls);
        Assert.False(pages.RequiresRefresh);
    }

    [Fact]
    public async Task OversizedCursorIsRejectedBeforeBecomingRetainedHistory()
    {
        using var pages = new BoundedPageCollection<int, int>(id => id);
        pages.Reset((_, _) => Task.FromResult(new PageDto<int>([1], new string('c', BoundedPageCollection<int, int>.MaximumCursorLength + 1), "v1", 10)));
        await pages.LoadMoreAsync();
        Assert.Empty(pages.Items);
        Assert.True(pages.RequiresRefresh);
        Assert.Equal(1, pages.RetainedBookmarkCount);
        Assert.False(pages.CanLoadMore);
    }
}
