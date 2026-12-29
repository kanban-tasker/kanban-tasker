using System.Collections.Specialized;
using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class IncrementalPageCollectionTests
{
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.PaymentRequired)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task DeniedContinuationClearsCachedRowsAndRequiresExplicitRefresh(HttpStatusCode status)
    {
        using var pages = new IncrementalPageCollection<Row, int>(row => row.Id);
        pages.Reset((cursor, _) => cursor is null ? Task.FromResult(Page([new(1, "Private")], "next", total: 2))
            : throw new KanbanApiException(status, "Unavailable", "paging_resource_not_found"));
        await pages.LoadMoreAsync();
        await pages.LoadMoreAsync();
        Assert.True(pages.IsAccessDenied);
        Assert.True(pages.RequiresRefresh);
        Assert.False(pages.CanLoadMore);
        Assert.Empty(pages.Items);
        Assert.Null(pages.TotalCount);
        await pages.RefreshAsync();
        Assert.False(pages.IsAccessDenied);
        Assert.Single(pages.Items);
    }

    [Fact]
    public async Task LoadsIncrementallyDeduplicatesAndKeepsFirstPageCount()
    {
        using var pages = new IncrementalPageCollection<Row, int>(row => row.Id);
        var calls = new List<string?>();
        pages.Reset((cursor, _) =>
        {
            calls.Add(cursor);
            return Task.FromResult(cursor is null
                ? Page([new(1, "One"), new(2, "Two")], "next", total: 3)
                : Page([new(2, "Duplicate"), new(3, "Three")]));
        });

        await pages.LoadMoreAsync();
        Assert.Equal([1, 2], pages.Items.Select(row => row.Id));
        Assert.True(pages.HasMore);
        await pages.LoadMoreAsync();
        await pages.LoadMoreAsync();
        Assert.Equal([1, 2, 3], pages.Items.Select(row => row.Id));
        Assert.Equal("Two", pages.Items[1].Name);
        Assert.Equal(3, pages.TotalCount);
        Assert.True(pages.IsComplete);
        Assert.Equal(new string?[] { null, "next" }, calls);
    }

    [Fact]
    public async Task ResetDiscardsLateSuccessAndDoesNotClearNewLoadingState()
    {
        using var pages = new IncrementalPageCollection<Row, int>(row => row.Id);
        var old = Pending();
        var current = Pending();
        pages.Reset((_, _) => old.Task);
        var oldLoad = pages.LoadMoreAsync();
        pages.Reset((_, _) => current.Task);
        var newLoad = pages.LoadMoreAsync();
        old.SetResult(Page([new(1, "Old account")]));
        await oldLoad;
        Assert.Empty(pages.Items);
        Assert.True(pages.IsLoading);
        current.SetResult(Page([new(2, "New account")]));
        await newLoad;
        Assert.Equal(2, Assert.Single(pages.Items).Id);
        Assert.False(pages.IsLoading);
    }

    [Fact]
    public async Task LateFailureCannotReplaceNewAccountState()
    {
        using var pages = new IncrementalPageCollection<Row, int>(row => row.Id);
        var old = Pending();
        pages.Reset((_, _) => old.Task);
        var oldLoad = pages.LoadMoreAsync();
        pages.Reset((_, _) => Task.FromResult(Page([new(2, "New")])));
        await pages.LoadMoreAsync();
        old.SetException(new KanbanApiException(HttpStatusCode.Unauthorized, "Expired"));
        await oldLoad;
        Assert.False(pages.HasError);
        Assert.Equal(2, Assert.Single(pages.Items).Id);
    }

    [Fact]
    public async Task ExternalOwnerFenceRejectsResponseWithoutReset()
    {
        using var pages = new IncrementalPageCollection<Row, int>(row => row.Id);
        var response = Pending();
        var ownerCurrent = true;
        pages.Reset((_, _) => response.Task, () => ownerCurrent);
        var load = pages.LoadMoreAsync();
        ownerCurrent = false;
        response.SetResult(Page([new(1, "Old workspace")]));
        await load;
        Assert.Empty(pages.Items);
    }

    [Fact]
    public async Task LateStaleCursorCannotRefreshOrConsumeReplacementQueryRefreshBudget()
    {
        using var pages = new IncrementalPageCollection<Row, int>(row => row.Id);
        var old = Pending();
        var oldCalls = 0;
        pages.Reset((_, _) => { oldCalls++; return old.Task; });
        var obsolete = pages.LoadMoreAsync();
        var calls = 0;
        pages.Reset((_, _) =>
        {
            if (++calls == 1) throw Changed();
            return Task.FromResult(Page([new(2, "Current")]));
        });
        old.SetException(Changed());
        await obsolete;
        await pages.LoadMoreAsync();
        Assert.Equal(1, oldCalls);
        Assert.Equal(2, calls);
        Assert.False(pages.RequiresRefresh);
        Assert.Equal(2, Assert.Single(pages.Items).Id);
    }

    [Fact]
    public async Task ConcurrentLoadMoreDoesNotDuplicateRequest()
    {
        using var pages = new IncrementalPageCollection<Row, int>(row => row.Id);
        var response = Pending();
        var calls = 0;
        pages.Reset((_, _) => { calls++; return response.Task; });
        var load = pages.LoadMoreAsync();
        await pages.LoadMoreAsync();
        Assert.Equal(1, calls);
        response.SetResult(Page([]));
        await load;
    }

    [Fact]
    public async Task StaleCursorRefreshesOnceThenRequiresExplicitAction()
    {
        using var pages = new IncrementalPageCollection<Row, int>(row => row.Id);
        var calls = new List<string?>();
        pages.Reset((cursor, _) =>
        {
            calls.Add(cursor);
            if (cursor is not null) throw Changed();
            return Task.FromResult(Page([new(calls.Count, "Fresh")], "next", version: calls.Count.ToString()));
        });
        await pages.LoadMoreAsync();
        await pages.LoadMoreAsync();
        Assert.Equal(3, Assert.Single(pages.Items).Id);
        await pages.LoadMoreAsync();
        await pages.LoadMoreAsync();
        Assert.True(pages.RequiresRefresh);
        Assert.Equal(4, calls.Count);
        await pages.RefreshAsync();
        Assert.False(pages.RequiresRefresh);
        Assert.Equal(5, Assert.Single(pages.Items).Id);
    }

    [Fact]
    public async Task FailedLoadMorePreservesRowsAndCursorForExplicitRetry()
    {
        using var pages = new IncrementalPageCollection<Row, int>(row => row.Id);
        var failed = false;
        pages.Reset((cursor, _) =>
        {
            if (cursor is null) return Task.FromResult(Page([new(1, "One")], "next"));
            if (!failed) { failed = true; throw new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Private details"); }
            return Task.FromResult(Page([new(2, "Two")]));
        });
        await pages.LoadMoreAsync();
        await pages.LoadMoreAsync();
        Assert.Single(pages.Items);
        Assert.True(pages.HasError);
        Assert.DoesNotContain("Private", pages.Error);
        await pages.LoadMoreAsync();
        Assert.Equal(2, pages.Items.Count);
        Assert.False(pages.HasError);
    }

    [Fact]
    public async Task RefreshKeepsRowsUntilSuccessfulAndUsesNoCollectionReset()
    {
        using var pages = new IncrementalPageCollection<Row, int>(row => row.Id);
        var second = Pending();
        var calls = 0;
        pages.Reset((_, _) => ++calls == 1 ? Task.FromResult(Page([new(1, "One"), new(2, "Two")])) : second.Task);
        await pages.LoadMoreAsync();
        var resets = 0;
        pages.Items.CollectionChanged += (_, args) => { if (args.Action == NotifyCollectionChangedAction.Reset) resets++; };
        var refresh = pages.RefreshAsync();
        Assert.Equal(2, pages.Items.Count);
        second.SetResult(Page([new(2, "Updated"), new(3, "Three")], version: "new"));
        await refresh;
        Assert.Equal([2, 3], pages.Items.Select(row => row.Id));
        Assert.Equal("Updated", pages.Items[0].Name);
        Assert.Equal(0, resets);
    }

    [Theory]
    [InlineData("next", "v1")]
    [InlineData(null, "other")]
    public async Task InvalidContinuationCannotAppendOrLoop(string? nextCursor, string version)
    {
        using var pages = new IncrementalPageCollection<Row, int>(row => row.Id);
        pages.Reset((cursor, _) => Task.FromResult(cursor is null
            ? Page([new(1, "One")], "next")
            : Page([new(2, "Invalid")], nextCursor, version: version)));
        await pages.LoadMoreAsync();
        await pages.LoadMoreAsync();
        Assert.Equal(1, Assert.Single(pages.Items).Id);
        Assert.True(pages.RequiresRefresh);
    }

    [Fact]
    public async Task DisposeCancelsAndDiscardsAnUncooperativeRead()
    {
        var pages = new IncrementalPageCollection<Row, int>(row => row.Id);
        var response = Pending();
        CancellationToken requestToken = default;
        pages.Reset((_, token) => { requestToken = token; return response.Task; });
        var load = pages.LoadMoreAsync();
        pages.Dispose();
        Assert.True(requestToken.IsCancellationRequested);
        response.SetResult(Page([new(1, "Old")]));
        await load;
        Assert.Empty(pages.Items);
        Assert.False(pages.CanLoadMore);
    }

    [Fact]
    public async Task ContinuationRetainsAuthorizedAggregateCountsAndResetDropsThem()
    {
        using var pages = new IncrementalPageCollection<Row, int>(row => row.Id);
        pages.Reset((cursor, _) => Task.FromResult(cursor is null
            ? new PageDto<Row>([new(1, "One")], "next", "v1", 2, new(80, 12))
            : Page([new(2, "Two")])));
        await pages.LoadMoreAsync();
        await pages.LoadMoreAsync();
        Assert.Equal(new PageCountsDto(80, 12), pages.Counts);
        pages.Reset((_, _) => Task.FromResult(Page([])));
        Assert.Null(pages.Counts);
        Assert.Null(pages.TotalCount);
    }

    private sealed record Row(int Id, string Name);
    private static TaskCompletionSource<PageDto<Row>> Pending() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static PageDto<Row> Page(IReadOnlyList<Row> rows, string? cursor = null, long? total = null, string version = "v1") => new(rows, cursor, version, total);
    private static KanbanApiException Changed() => new(HttpStatusCode.Conflict, "Changed", "paging_collection_changed");
}
