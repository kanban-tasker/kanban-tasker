using System.Reflection;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.ViewModels;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class TaskSchedulerPagingTests
{
    [Fact]
    public void CloudSessionEventsDoNotClearLocalCalendarState()
    {
        var state = new Fixture();
        state.Owner.Cloud = false;
        var model = Create(state);
        model.Occurrences.Add(new() { Id = "local" });
        state.Owner.ChangeAccount();
        state.Owner.ChangeWorkspace();
        Assert.Equal("local", Assert.Single(model.Occurrences).Id);
        model.Deactivate();
    }

    [Fact]
    public async Task CalendarAutomaticallyLoadsCompleteVisibleRange()
    {
        var state = new Fixture();
        var model = Create(state);
        await model.RefreshAsync();
        Assert.Equal(2, state.Requests);
        Assert.Equal(2, model.Occurrences.Count);
        Assert.True(model.SchedulePages.IsComplete);
        Assert.True(model.IsScheduleResultComplete);
        model.Deactivate();
    }

    [Fact]
    public async Task WorkspaceChangeRejectsDelayedCalendarAndClearsOldOccurrences()
    {
        var state = new Fixture();
        var delayed = new TaskCompletionSource<SchedulePageReadResult>();
        state.First = delayed.Task;
        var model = Create(state);
        var loading = model.RefreshAsync();
        state.Owner.ChangeWorkspace();
        delayed.SetResult(new(new([new() { Id = "old" }], null, "v1", 1), null, null));
        await loading;
        Assert.Empty(model.Occurrences);
        Assert.False(model.IsEditorOpen);
        model.Deactivate();
    }

    [Fact]
    public async Task EmptyStateRequiresCompletedSuccessfulCalendarRead()
    {
        var state = new Fixture();
        var delayed = new TaskCompletionSource<SchedulePageReadResult>();
        state.First = delayed.Task;
        var model = Create(state);
        var notifications = new List<string?>();
        model.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);

        Assert.False(model.IsScheduleResultComplete);
        var loading = model.RefreshAsync();
        Assert.True(model.IsLoading);
        Assert.False(model.IsScheduleResultComplete);

        delayed.SetResult(new(new([], null, "empty-v1", 0, ProjectionId: Fixture.Projection), null, null));
        await loading;
        Assert.Empty(model.Occurrences);
        Assert.True(model.IsScheduleResultComplete);
        Assert.Contains(nameof(model.IsScheduleResultComplete), notifications);

        state.Owner.ChangeWorkspace();
        Assert.False(model.IsScheduleResultComplete);
        model.Deactivate();
    }

    [Fact]
    public async Task FailedCalendarReadDoesNotClaimEmptyResult()
    {
        var state = new Fixture
        {
            First = Task.FromException<SchedulePageReadResult>(new HttpRequestException("Fixture outage"))
        };
        var model = Create(state);

        await model.RefreshAsync();

        Assert.False(model.IsLoading);
        Assert.True(model.HasLoadError);
        Assert.False(model.IsScheduleResultComplete);
        model.Deactivate();
    }

    [Fact]
    public async Task CalendarPreparationHonorsRetryAfterAndAutomaticallyCompletesEmptyRange()
    {
        var state = new Fixture();
        var firstRead = DateTimeOffset.UtcNow;
        var delay = TimeSpan.FromMilliseconds(150);
        state.Read = (_, projection, _) =>
        {
            if (state.Requests == 1)
            {
                firstRead = DateTimeOffset.UtcNow;
                return Task.FromResult(new SchedulePageReadResult(null,
                    new(Fixture.Projection, "queued", "/status", 0, 0, null, firstRead.AddMinutes(5)), delay));
            }
            Assert.Equal(Fixture.Projection, projection);
            Assert.True(DateTimeOffset.UtcNow - firstRead >= delay);
            return Task.FromResult(new SchedulePageReadResult(new([], null, "empty-v1", 0,
                ProjectionId: Fixture.Projection), null, null));
        };
        var model = Create(state);
        var loading = model.RefreshAsync();
        Assert.Equal(1, state.Requests);
        Assert.False(model.SchedulePages.IsComplete);
        Assert.False(model.SchedulePages.CanLoadMore);
        Assert.False(model.RefreshCommand.CanExecute(null));
        Assert.Contains("Preparing", model.SchedulePages.PreparationMessage);
        Assert.Equal("Preparing calendar…", model.SchedulerActivityMessage);
        Assert.False(model.IsScheduleResultComplete);
        Assert.Empty(model.LoadErrorMessage);
        await loading;
        Assert.Equal(2, state.Requests);
        Assert.True(model.IsScheduleResultComplete);
        Assert.Empty(model.Occurrences);
        model.Deactivate();
    }

    private static TaskSchedulerViewModel Create(Fixture state) => new(
        Proxy<IBoardServices>(state), Proxy<ITaskServices>(state), Proxy<MyPlatePagingTests.IPagedAgenda>(state),
        Proxy<ISettingsService>(state), Proxy<IBackendSessionService>(state), Proxy<IWorkspaceSelectionService>(state));

    private static T Proxy<T>(Fixture state) where T : class
    {
        var result = DispatchProxy.Create<T, SchedulerProxy>();
        ((SchedulerProxy)(object)result).Fixture = state;
        ((SchedulerProxy)(object)result).State = state.Owner;
        return result;
    }

    public sealed class Fixture
    {
        public List<AgendaQuery> Queries { get; } = [];
        public static Guid Projection { get; } = Guid.Parse("3a9f328e-c794-4c94-8e95-e4a0a6894cd6");
        public Func<PageRequest, Guid?, ScheduleOccurrenceSeekQuery?, Task<SchedulePageReadResult>>? Read { get; set; }
        public Func<CancellationToken, Task<SchedulePageReadResult>>? ReadWithCancellation { get; set; }
        public TaskDto? EditorTask { get; set; }
        public MyPlatePagingTests.Fixture Owner { get; } = new();
        public int Requests { get; set; }
        public int LocalRequests { get; set; }
        public Task<SchedulePageReadResult> First { get; set; } = Task.FromResult(new SchedulePageReadResult(
            new([new() { Id = "one", ProjectionOrdinal = 91 }], "next", "v1", 2, ProjectionId: Projection), null, null));
        public Task<SchedulePageReadResult> Next { get; set; } = Task.FromResult(new SchedulePageReadResult(
            new([new() { Id = "two", ProjectionOrdinal = 7 }], null, "v1", ProjectionId: Projection), null, null));
    }

    public class SchedulerProxy : MyPlatePagingTests.FixtureProxy
    {
        public Fixture Fixture { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "GetTask" && Fixture.EditorTask is not null) return Fixture.EditorTask;
            if (method?.Name == "GetColumns" && Fixture.EditorTask is not null)
                return new List<ColumnDto> { new() { ColumnName = "Open" } };
            if (method?.Name == "Get") return args![1];
            if (method?.Name == "GetScheduleAsync") Fixture.LocalRequests++;
            if (method?.Name == "ReadSchedulePageAsync")
            {
                Fixture.Queries.Add((AgendaQuery)args![0]!);
                Fixture.Requests++;
                if (Fixture.ReadWithCancellation is not null)
                    return Fixture.ReadWithCancellation((CancellationToken)args![3]!);
                var page = (PageRequest)args![1]!;
                if (Fixture.Read is not null)
                    return Fixture.Read(page, (Guid?)args[2], (ScheduleOccurrenceSeekQuery?)args[5]);
                return page.Cursor is null ? Fixture.First : Fixture.Next;
            }
            return base.Invoke(method, args);
        }
    }
}
