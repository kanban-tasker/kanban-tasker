using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class ScheduleWindowRecoveryTests
{
    [Fact]
    public async Task CompleteRangeStopsAfterSecondProjectionReplacement()
    {
        using var state = new SchedulePageCollection(retainCompleteRange: true);
        var calls = 0;
        state.Reset((_, _, _, _) =>
        {
            calls++;
            if (calls is 1 or 3) return Ready(Guid.NewGuid(), "first", 91, "next", 2);
            throw new KanbanApiException(HttpStatusCode.Conflict, "Changed", "paging_collection_changed");
        }, () => true);
        await state.LoadMoreAsync();
        await state.LoadMoreAsync();
        await state.LoadMoreAsync();
        Assert.Equal(4, calls);
        Assert.True(state.RequiresRefresh);
        Assert.False(state.IsComplete);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompleteRangeRejectsMissingRowsOrCyclicContinuation(bool cyclicCursor)
    {
        using var state = new SchedulePageCollection(retainCompleteRange: true);
        var projection = Guid.NewGuid();
        var calls = 0;
        state.Reset((_, _, _, _) => ++calls switch
        {
            1 => Ready(projection, "first", 91, "next", 4),
            2 => Ready(projection, "second", 7, "later", 4),
            _ => Ready(projection, "third", 5, cyclicCursor ? "next" : null, 4)
        }, () => true);
        await state.LoadMoreAsync();
        await state.LoadMoreAsync();
        await state.LoadMoreAsync();
        Assert.Equal(3, calls);
        Assert.Equal(2, state.Items.Count);
        Assert.True(state.RequiresRefresh);
        Assert.False(state.IsComplete);
    }

    [Fact]
    public async Task ExpiredProjectionUsesOneFreshReadWithoutOldCursorOrOrdinal()
    {
        using var state = new SchedulePageCollection();
        var original = Guid.NewGuid();
        var replacement = Guid.NewGuid();
        var calls = 0;
        state.Reset((page, projection, seek, _) =>
        {
            calls++;
            if (calls == 1) return Ready(original, "old", 91, "expired", 2);
            if (calls == 2)
            {
                Assert.Equal(original, projection);
                Assert.Equal("expired", page.Cursor);
                throw new KanbanApiException(HttpStatusCode.Conflict, "Expired", "paging_collection_changed");
            }
            Assert.Null(projection);
            Assert.Null(page.Cursor);
            Assert.Null(seek);
            Assert.Equal(50, page.PageSize);
            return Ready(replacement, "new", 8_000_000_000L, null, 1);
        }, () => true);

        await state.LoadMoreAsync();
        await state.LoadMoreAsync();

        Assert.Equal(3, calls);
        Assert.Equal("new", Assert.Single(state.Items).Id);
        Assert.True(state.IsComplete);
        Assert.False(state.HasError);
    }

    [Fact]
    public async Task ReplacementFailureDoesNotLoopOrDiscardLastKnownRows()
    {
        using var state = new SchedulePageCollection();
        var projection = Guid.NewGuid();
        var calls = 0;
        state.Reset((_, _, _, _) =>
        {
            if (++calls == 1) return Ready(projection, "retained", 31, "expired", 2);
            throw new KanbanApiException(HttpStatusCode.Conflict, "Expired", "paging_collection_changed");
        }, () => true);

        await state.LoadMoreAsync();
        await state.LoadMoreAsync();

        Assert.Equal(3, calls);
        Assert.Equal("retained", Assert.Single(state.Items).Id);
        Assert.True(state.RequiresRefresh);
        Assert.False(state.IsComplete);
        Assert.False(state.CanLoadMore);
        Assert.True(state.CanLoadBeginning);
    }

    [Theory]
    [InlineData(403)]
    [InlineData(401)]
    [InlineData(402)]
    [InlineData(404)]
    public async Task AccessLossRetiresRowsWithoutAutomaticReads(int status)
    {
        using var state = new SchedulePageCollection();
        var projection = Guid.NewGuid();
        var calls = 0;
        state.Reset((_, _, _, _) => ++calls == 1
            ? Ready(projection, "private", 31, "later", 2)
            : throw new KanbanApiException((HttpStatusCode)status, "Denied"), () => true);

        await state.LoadMoreAsync();
        await state.LoadMoreAsync();
        await state.LoadMoreAsync();

        Assert.Equal(2, calls);
        Assert.Empty(state.Items);
        Assert.Null(state.TotalCount);
        Assert.True(state.IsAccessDenied);
        Assert.False(state.CanLoadBeginning);
    }

    [Fact]
    public async Task MalformedRetryDelayCannotOverflowOrTriggerMoreRequests()
    {
        using var state = new SchedulePageCollection();
        var calls = 0;
        state.Reset((_, _, _, _) =>
        {
            calls++;
            throw new KanbanApiException(HttpStatusCode.TooManyRequests, "Busy", retryAfter: TimeSpan.MaxValue);
        }, () => true);

        await state.LoadMoreAsync();
        await state.LoadMoreAsync();

        Assert.Equal(1, calls);
        Assert.True(state.IsCoolingDown);
        Assert.False(state.CanLoadMore);
        Assert.True(state.HasError);
    }

    [Theory]
    [InlineData("same-ordinal")]
    [InlineData("changed-count")]
    [InlineData("false-empty")]
    public async Task InvalidContinuationPreservesRowsAndRequiresExplicitRefresh(string defect)
    {
        using var state = new SchedulePageCollection();
        var projection = Guid.NewGuid();
        var calls = 0;
        state.Reset((_, _, _, _) =>
        {
            if (++calls == 1) return Ready(projection, "retained", 91, "later", 2);
            return defect switch
            {
                "same-ordinal" => Ready(projection, "different", 91, null, 2),
                "changed-count" => Ready(projection, "next", 7, null, 3),
                _ => Task.FromResult(new SchedulePageReadResult(new([], null, "v1", 2,
                    ProjectionId: projection), null, null))
            };
        }, () => true);

        await state.LoadMoreAsync();
        await state.LoadMoreAsync();

        Assert.Equal(2, calls);
        Assert.Equal("retained", Assert.Single(state.Items).Id);
        Assert.True(state.RequiresRefresh);
        Assert.False(state.IsComplete);
    }

    private static Task<SchedulePageReadResult> Ready(Guid projection, string id, long ordinal, string? cursor, long count) =>
        Task.FromResult(new SchedulePageReadResult(new([new() { Id = id, ProjectionOrdinal = ordinal }],
            cursor, "v1", count, ProjectionId: projection), null, null));
}
