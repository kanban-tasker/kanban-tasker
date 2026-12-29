using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class ClientAccountDeletionObserverTests
{
    private static AccountDeletionOperationDto Pending(int retry = 5) => new("pending", false, null, retry, null, "fixture");

    [Fact]
    public async Task StopsAfterConfirmedCompletion()
    {
        var reads = 0;
        var published = new List<AccountDeletionOperationDto>();
        var completed = Pending() with { State = "completed", Deleted = true };
        var result = await new ClientAccountDeletionObserver(new ImmediateClock()).ObserveAsync(Pending(),
            () => { reads++; return Task.FromResult<AccountDeletionOperationDto?>(completed); },
            value => { published.Add(value); return Task.CompletedTask; }, () => true);
        Assert.Same(completed, result);
        Assert.Equal(1, reads);
        Assert.Single(published);
    }

    [Theory]
    [InlineData(5, 12)]
    [InlineData(30, 2)]
    [InlineData(61, 0)]
    public async Task BoundsPollingAndHonorsServerDelay(int retry, int expected)
    {
        var clock = new ImmediateClock();
        var reads = 0;
        var pending = Pending(retry);
        var result = await new ClientAccountDeletionObserver(clock).ObserveAsync(pending,
            () => { reads++; return Task.FromResult<AccountDeletionOperationDto?>(pending); },
            _ => Task.CompletedTask, () => true);
        Assert.False(result.Deleted);
        Assert.Equal(expected, reads);
        Assert.All(clock.Delays, delay => Assert.Equal(TimeSpan.FromSeconds(retry), delay));
    }

    [Theory]
    [InlineData("reconciliation_required")]
    [InlineData("reauthorization_required")]
    public async Task AttentionNeverRetries(string state)
    {
        var reads = 0;
        await new ClientAccountDeletionObserver(new ImmediateClock()).ObserveAsync(Pending() with { State = state },
            () => { reads++; return Task.FromResult<AccountDeletionOperationDto?>(Pending()); },
            _ => Task.CompletedTask, () => true);
        Assert.Equal(0, reads);
    }

    [Fact]
    public async Task AccountChangeDuringReadCannotPublishOrSignOutNewAccount()
    {
        var owns = true;
        var published = false;
        await new ClientAccountDeletionObserver(new ImmediateClock()).ObserveAsync(Pending(),
            () => { owns = false; return Task.FromResult<AccountDeletionOperationDto?>(Pending() with { State = "completed", Deleted = true }); },
            _ => { published = true; return Task.CompletedTask; }, () => owns);
        Assert.False(published);
    }

    private sealed class ImmediateClock : TimeProvider
    {
        public List<TimeSpan> Delays { get; } = [];
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Delays.Add(dueTime);
            return new Timer(callback, state, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }
}
