using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class SchedulePageCollectionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedFollowupDoesNotHideItsErrorBehindEarlierPreparation(bool transportFailure)
    {
        using var state = new SchedulePageCollection();
        var projection = Guid.NewGuid();
        var requests = 0;
        state.Reset((_, identity, _, _) =>
        {
            requests++;
            if (requests == 1)
                return Task.FromResult(new SchedulePageReadResult(null,
                    new(projection, "queued", "/status", 0, 0, null, DateTimeOffset.UtcNow.AddMinutes(5)), TimeSpan.Zero));

            Assert.Equal(projection, identity);
            if (transportFailure) throw new HttpRequestException("Synthetic preparation transport failure.");
            return Task.FromResult(new SchedulePageReadResult(null,
                new(projection, "failed", "/status", 0, 0, null, DateTimeOffset.UtcNow.AddMinutes(5)), null));
        }, () => true);

        await state.LoadMoreAsync();
        Assert.Contains("Preparing", state.PreparationMessage);

        await state.LoadMoreAsync();

        Assert.Equal(2, requests);
        Assert.Empty(state.PreparationMessage);
        Assert.True(state.HasError);
        Assert.False(state.IsComplete);
        Assert.Empty(state.Items);
        Assert.Contains("could not finish loading", state.Error);
    }

    [Fact]
    public async Task PreparationRetryKeepsProjectionIdentityWithoutAutomaticRequestLoop()
    {
        using var state = new SchedulePageCollection();
        var projection = Guid.NewGuid();
        var requests = 0;
        state.Reset((page, identity, _, _) =>
        {
            requests++;
            if (requests == 1)
            {
                Assert.Null(identity);
                return Task.FromResult(new SchedulePageReadResult(null,
                    new(projection, "queued", "/status", 0, 0, null, DateTimeOffset.UtcNow.AddMinutes(5)), TimeSpan.Zero));
            }
            Assert.Equal(projection, identity);
            return Task.FromResult(new SchedulePageReadResult(new([new() { Id = "1", ProjectionOrdinal = 91 }], "next", "v1", 500, ProjectionId: projection), null, null));
        }, () => true);
        await state.LoadMoreAsync();
        Assert.Equal(1, requests);
        Assert.Empty(state.Items);
        Assert.False(state.IsComplete);
        Assert.Contains("Preparing", state.PreparationMessage);
        await state.LoadMoreAsync();
        Assert.Equal(2, requests);
        Assert.Equal("1 of 500 calendar entries loaded", state.Completeness);
        Assert.Empty(state.PreparationMessage);
    }

    [Fact]
    public async Task RetryAfterPreventsPrematureFollowup()
    {
        using var state = new SchedulePageCollection();
        var requests = 0;
        state.Reset((_, _, _, _) =>
        {
            requests++;
            return Task.FromResult(new SchedulePageReadResult(null,
                new(Guid.NewGuid(), "processing", "/status", 10, 0, null, DateTimeOffset.UtcNow.AddMinutes(5)), TimeSpan.FromMinutes(1)));
        }, () => true);
        await state.LoadMoreAsync();
        Assert.True(state.IsCoolingDown);
        Assert.False(state.CanLoadMore);
        await state.LoadMoreAsync();
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task OldPreparationCannotRepopulateReplacedQuery()
    {
        using var state = new SchedulePageCollection();
        var pending = new TaskCompletionSource<SchedulePageReadResult>();
        state.Reset((_, _, _, _) => pending.Task, () => true);
        var old = state.LoadMoreAsync();
        state.Reset((_, _, _, _) => Task.FromResult(new SchedulePageReadResult(new([], null, "new", 0, ProjectionId: Guid.NewGuid()), null, null)), () => true);
        await state.LoadMoreAsync();
        pending.SetResult(new(null, new(Guid.NewGuid(), "queued", "/old", 0, 0, null, DateTimeOffset.UtcNow), TimeSpan.FromMinutes(1)));
        await old;
        Assert.True(state.IsComplete);
        Assert.False(state.IsCoolingDown);
        Assert.Empty(state.PreparationMessage);
    }
}
