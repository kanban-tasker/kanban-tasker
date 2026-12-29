using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.ViewModels;
using Microsoft.Extensions.Options;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class TaskSchedulerCompleteRangeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SkippedDayIsCompleteWithoutRequestingAZeroLengthRange(bool cloud)
    {
        var state = new TaskSchedulerPagingTests.Fixture();
        state.Owner.Cloud = cloud;
        var model = Create(state, ScheduleTimedLayoutTimeZoneTests.DatelineTestZone);
        try
        {
            model.SelectedViewMode = KanbanTasker.Shared.Enums.ScheduleViewMode.Day;
            model.SelectedDate = new DateTimeOffset(2011, 12, 30, 12, 0, 0, TimeSpan.Zero);
            model.Occurrences.Add(new() { Id = "previous-day" });
            await model.RefreshAsync();
            Assert.Empty(model.Occurrences);
            Assert.Equal(0, state.Requests);
            Assert.Equal(0, state.LocalRequests);
            Assert.False(model.HasLoadError);
            Assert.True(model.IsScheduleResultComplete);
            if (cloud)
            {
                Assert.Equal(0L, model.SchedulePages.TotalCount);
                Assert.False(model.SchedulePages.CanLoadMore);
                model.SelectedDate = model.SelectedDate.AddDays(1);
                await model.RefreshAsync();
                Assert.Equal(2, state.Requests);
                Assert.Equal(2, model.Occurrences.Count);
            }
        }
        finally { model.Deactivate(); }
    }

    [Fact]
    public async Task CalendarRetainsThousandOccurrencesInServerOrderWithinVisibleRange()
    {
        var state = new TaskSchedulerPagingTests.Fixture();
        var source = Enumerable.Range(0, 1000).Select(index => new ScheduleOccurrenceDto
        {
            Id = $"occurrence-{index}",
            ProjectionOrdinal = 8_000_000_000L - index * 3L,
            StartsAt = DateTimeOffset.UtcNow.AddMinutes(index),
            EndsAt = DateTimeOffset.UtcNow.AddMinutes(index + 1)
        }).ToArray();
        state.Read = (page, projection, seek) =>
        {
            Assert.Equal(50, page.PageSize);
            Assert.Null(seek);
            if (state.Requests > 1) Assert.Equal(TaskSchedulerPagingTests.Fixture.Projection, projection);
            var start = page.Cursor is null ? 0 : int.Parse(page.Cursor);
            var rows = source.Skip(start).Take(page.PageSize).ToArray();
            var next = start + rows.Length < source.Length ? (start + rows.Length).ToString() : null;
            return Task.FromResult(new SchedulePageReadResult(new(rows, next, "calendar-v1", source.Length,
                ProjectionId: TaskSchedulerPagingTests.Fixture.Projection), null, null));
        };
        var model = Create(state);
        try
        {
            await model.RefreshAsync();
            Assert.Equal(20, state.Requests);
            Assert.Equal(source.Select(item => item.Id), model.Occurrences.Select(item => item.Id));
            Assert.Equal(source.Select(item => item.ProjectionOrdinal), model.Occurrences.Select(item => item.ProjectionOrdinal));
            Assert.True(model.IsScheduleResultComplete);
            Assert.False(model.SchedulePages.CanLoadMore);
            Assert.False(model.SchedulePages.HasEarlier);
        }
        finally { model.Deactivate(); }
    }

    [Fact]
    public async Task QueryReplacementCannotPublishAnOldCalendarBeforeDebouncedRefreshStarts()
    {
        var state = new TaskSchedulerPagingTests.Fixture();
        var pending = new TaskCompletionSource<SchedulePageReadResult>();
        state.First = pending.Task;
        var model = Create(state);
        var loading = model.RefreshAsync();
        model.QueryText = "replacement query";
        pending.SetResult(new(new([new() { Id = "old", ProjectionOrdinal = 17 }], null, "old-v1", 1,
            ProjectionId: TaskSchedulerPagingTests.Fixture.Projection), null, null));
        await loading;
        Assert.Empty(model.Occurrences);
        Assert.Empty(model.SchedulePages.Items);
        model.Deactivate();
    }

    [Fact]
    public async Task DeactivationCancelsPreparationWaitWithoutAnotherRead()
    {
        var state = new TaskSchedulerPagingTests.Fixture
        {
            First = Task.FromResult(new SchedulePageReadResult(null,
                new(TaskSchedulerPagingTests.Fixture.Projection, "processing", "/status", 0, 0, null,
                    DateTimeOffset.UtcNow.AddMinutes(5)), TimeSpan.FromMinutes(1)))
        };
        var model = Create(state);
        var loading = model.RefreshAsync();
        Assert.Equal(1, state.Requests);
        model.Deactivate();
        await loading.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, state.Requests);
        Assert.Empty(model.Occurrences);
    }

    [Fact]
    public async Task NavigationCancelsInFlightTransportWithoutPublishingAnError()
    {
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new ApiTimeoutHandler(Options.Create(new ApiClientOptions()))
        {
            InnerHandler = new PendingReadHandler(entered)
        });
        var state = new TaskSchedulerPagingTests.Fixture
        {
            ReadWithCancellation = async cancellationToken =>
            {
                using var response = await client.GetAsync("http://localhost/api/v1/agenda/schedule", cancellationToken);
                return new(new([], null, "empty-v1", 0, ProjectionId: TaskSchedulerPagingTests.Fixture.Projection), null, null);
            }
        };
        var model = Create(state);
        try
        {
            var loading = model.RefreshAsync();
            var transportToken = await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            model.Deactivate();
            Assert.True(transportToken.IsCancellationRequested);

            // Cancellation is synchronous; draining the async pipeline also depends on
            // the test runner scheduling its continuations. This is a hang watchdog.
            await loading.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(1, state.Requests);
            Assert.Empty(model.Occurrences);
            Assert.False(model.IsLoading);
            Assert.False(model.HasLoadError);
        }
        finally
        {
            model.Deactivate();
        }
    }

    private sealed class PendingReadHandler(TaskCompletionSource<CancellationToken> entered) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            entered.TrySetResult(cancellationToken);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task ExpiredPreparationFailsWithoutContinuousPolling()
    {
        var state = new TaskSchedulerPagingTests.Fixture
        {
            First = Task.FromResult(new SchedulePageReadResult(null,
                new(TaskSchedulerPagingTests.Fixture.Projection, "processing", "/status", 0, 0, null,
                    DateTimeOffset.UtcNow.AddSeconds(-1)), TimeSpan.FromMinutes(1)))
        };
        var model = Create(state);
        await model.RefreshAsync();
        Assert.Equal(1, state.Requests);
        Assert.True(model.HasLoadError);
        Assert.False(model.IsScheduleResultComplete);
        Assert.Empty(model.SchedulePages.PreparationMessage);
        Assert.True(model.RefreshCommand.CanExecute(null));
        model.Deactivate();
    }

    [Fact]
    public async Task ContinuationFailureStopsAndDoesNotClaimComplete()
    {
        var state = new TaskSchedulerPagingTests.Fixture
        {
            Next = Task.FromException<SchedulePageReadResult>(new HttpRequestException("Fixture outage"))
        };
        var model = Create(state);
        await model.RefreshAsync();
        Assert.Equal(2, state.Requests);
        Assert.Single(model.Occurrences);
        Assert.True(model.HasLoadError);
        Assert.False(model.IsScheduleResultComplete);
        model.Deactivate();
    }

    [Fact]
    public async Task TimeZoneChangeRejectsInFlightProjectionAndRestartsWithoutItsCursor()
    {
        var state = new TaskSchedulerPagingTests.Fixture();
        var delayed = new TaskCompletionSource<SchedulePageReadResult>();
        state.First = delayed.Task;
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Detroit");
        var model = Create(state, () => zone);
        try
        {
            var loading = model.RefreshAsync();
            Assert.Equal(zone.Id, Assert.Single(state.Queries).TimeZoneId);
            zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kathmandu");
            delayed.SetResult(new(new([new() { Id = "old-zone" }], null, "old-v1", 1,
                ProjectionId: TaskSchedulerPagingTests.Fixture.Projection), null, null));
            await loading;
            Assert.Empty(model.Occurrences);
            state.First = Task.FromResult(new SchedulePageReadResult(new([], null, "new-v1", 0,
                ProjectionId: TaskSchedulerPagingTests.Fixture.Projection), null, null));
            await model.RefreshTimeZoneAsync();
            Assert.Equal(2, state.Requests);
            Assert.Equal(zone.Id, state.Queries.Last().TimeZoneId);
            Assert.True(model.IsScheduleResultComplete);
        }
        finally { model.Deactivate(); }
    }

    [Theory]
    [InlineData("Eastern Standard Time", 7, -300)]
    [InlineData("Cen. Australia Standard Time", 1, 570)]
    public async Task DisablingDstUnderTheSameZoneIdReplacesTheProjection(string id, int month, int standardMinutes)
    {
        var registered = TimeZoneInfo.FindSystemTimeZoneById(id);
        var zone = registered;
        var pending = new TaskCompletionSource<SchedulePageReadResult>();
        var state = new TaskSchedulerPagingTests.Fixture { First = pending.Task };
        var model = Create(state, () => zone);
        try
        {
            model.SelectedDate = new DateTimeOffset(2026, month, 15, 12, 0, 0, TimeSpan.Zero);
            model.SelectedViewMode = KanbanTasker.Shared.Enums.ScheduleViewMode.Day;
            var initial = model.RefreshAsync();
            Assert.Equal(id, Assert.Single(state.Queries).TimeZoneId);

            zone = TimeZoneInfo.CreateCustomTimeZone(id, registered.BaseUtcOffset, id, id);
            pending.SetResult(new(new([new() { Id = "stale" }], null, "old", 1,
                ProjectionId: TaskSchedulerPagingTests.Fixture.Projection), null, null));
            await initial;
            Assert.Empty(model.Occurrences);

            state.First = Task.FromResult(new SchedulePageReadResult(new([], null, "new", 0,
                ProjectionId: TaskSchedulerPagingTests.Fixture.Projection), null, null));
            await model.RefreshTimeZoneAsync();
            var fixedQuery = state.Queries.Last();
            Assert.Null(fixedQuery.TimeZoneId);
            var midnight = new DateTimeOffset(2026, month, 15, 0, 0, 0, TimeSpan.FromMinutes(standardMinutes));
            Assert.True(midnight.EqualsExact(fixedQuery.From!.Value));
            Assert.True(midnight.AddDays(1).EqualsExact(fixedQuery.To!.Value));
            await model.RefreshTimeZoneAsync();
            Assert.Equal(2, state.Requests);

            zone = registered;
            await model.RefreshTimeZoneAsync();
            Assert.Equal(3, state.Requests);
            Assert.Equal(id, state.Queries.Last().TimeZoneId);
            Assert.Equal(midnight.Offset + TimeSpan.FromHours(1), state.Queries.Last().From!.Value.Offset);
        }
        finally { model.Deactivate(); }
    }

    private static TaskSchedulerViewModel Create(TaskSchedulerPagingTests.Fixture state, Func<TimeZoneInfo>? zone = null) => new(
        Proxy<IBoardServices>(state), Proxy<ITaskServices>(state), Proxy<MyPlatePagingTests.IPagedAgenda>(state),
        Proxy<ISettingsService>(state), Proxy<IBackendSessionService>(state), Proxy<IWorkspaceSelectionService>(state), timeZoneProvider: zone);

    private static T Proxy<T>(TaskSchedulerPagingTests.Fixture state) where T : class
    {
        var result = DispatchProxy.Create<T, TaskSchedulerPagingTests.SchedulerProxy>();
        ((TaskSchedulerPagingTests.SchedulerProxy)(object)result).Fixture = state;
        ((TaskSchedulerPagingTests.SchedulerProxy)(object)result).State = state.Owner;
        return result;
    }
}
