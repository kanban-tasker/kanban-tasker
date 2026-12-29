using System.Reflection;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class TaskScheduleQuickAddTests
{
    [Fact]
    public async Task Columns_LoadOutsideUiContext_AndKeepPositionOrder()
    {
        SynchronizationContext? serviceContext = null;
        var columns = Stub<IBoardServices>((name, _) =>
        {
            if (name != "GetColumns") return null;
            serviceContext = SynchronizationContext.Current;
            return new List<ColumnDto>
            {
                new() { ColumnName = "Review", Position = 2 },
                new() { ColumnName = "Open", Position = 1 }
            };
        });
        var subject = Create(columns);
        var result = await StartOnUiContext(() => subject.GetColumnNamesAsync(7));
        Assert.Null(serviceContext);
        Assert.Equal(new[] { "Open", "Review" }, result);
    }

    [Fact]
    public async Task ColumnFailure_IsReturnedToAwaitingDialog()
    {
        var boards = Stub<IBoardServices>((_, _) => throw new InvalidOperationException("Offline"));
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => StartOnUiContext(() => Create(boards).GetColumnNamesAsync(7)));
        Assert.Equal("Offline", failure.Message);
    }

    [Fact]
    public async Task LocalColumnPickerKeepsPositionOrderAndRequiresNoRemoteClient()
    {
        var boards = Stub<IBoardServices>((name, _) => name == "GetColumns"
            ? new List<ColumnDto> { new() { ColumnName = "Review", Position = 2 }, new() { ColumnName = "Open", Position = 1 } }
            : null);
        var subject = Create(boards);
        await subject.RefreshQuickColumnsAsync(new(7, 3, "Workspace", "Board", "", DateTimeOffset.UnixEpoch, null, 0));
        Assert.Equal(["Open", "Review"], subject.QuickColumnPicker.Names);
        Assert.Equal("Open", subject.QuickColumnPicker.SelectedName);
        subject.CancelQuickColumnReads();
        Assert.Empty(subject.QuickColumnPicker.Names);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Save_RunsOutsideUiContext_Once_AndPreservesSelectedDate(bool succeeds)
    {
        var saved = new List<TaskDto>();
        SynchronizationContext? saveContext = null;
        var boards = Stub<IBoardServices>((name, _) => name switch
        {
            "GetColumns" => new List<ColumnDto> { new() { ColumnName = "Open" } },
            "GetBoards" => new List<BoardDto>(),
            _ => null
        });
        var tasks = Stub<ITaskServices>((name, args) =>
        {
            if (name != "SaveTask") return null;
            saveContext = SynchronizationContext.Current;
            var task = (TaskDto)args![0]!;
            saved.Add(task);
            return new RowOpResult<TaskDto>(task) { Success = succeeds };
        });
        var subject = Create(boards, tasks);
        var due = new DateTimeOffset(2026, 9, 26, 0, 0, 0, TimeSpan.FromHours(-4));
        var result = await StartOnUiContext(() => subject.AddTaskAsync(
            new BoardDto { Id = 7 }, "Open", "Calendar draft", "Notes", "High",
            due, new TimeSpan(14, 30, 0), "None"));
        Assert.Equal(succeeds, result);
        Assert.Null(saveContext);
        var created = Assert.Single(saved);
        var civilTime = new DateTime(2026, 9, 26, 14, 30, 0, DateTimeKind.Unspecified);
        Assert.Equal(new DateTimeOffset(civilTime, TimeZoneInfo.Local.GetUtcOffset(civilTime)), created.DueAt);
        Assert.Equal("Calendar draft", created.Title);
        Assert.Equal("Open", created.Category);
        Assert.False(subject.HasLoadError);
    }

    [Fact]
    public async Task EmptyTitle_DoesNotCallBackend()
    {
        var subject = Create(Stub<IBoardServices>((_, _) => throw new Exception("Unexpected read")));
        Assert.False(await subject.AddTaskAsync(new BoardDto { Id = 7 }, "Open", " ", "", "None", null, null, "None"));
    }

    [Fact]
    public async Task InvalidTime_DoesNotReadOrMutateBeforeReturningDraftError()
    {
        var subject = Create(Stub<IBoardServices>((_, _) => throw new Exception("Unexpected read")),
            Stub<ITaskServices>((_, _) => throw new Exception("Unexpected mutation")));
        var failure = await Assert.ThrowsAsync<ArgumentException>(() => subject.AddTaskAsync(
            new BoardDto { Id = 7 }, "Open", "Retained draft", "", "None",
            new DateTimeOffset(2026, 9, 29, 0, 0, 0, TimeSpan.Zero), TimeSpan.FromDays(1), "None"));
        Assert.Contains("Choose a valid time", failure.Message);
    }

    [Fact]
    public async Task SelectedDayRows_HideWhileRefreshing_AndAfterFailure()
    {
        var calendarRead = new TaskCompletionSource<CalendarAgendaDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var boards = Stub<IBoardServices>((_, _) => new List<BoardDto>());
        var agenda = Stub<IAgendaService>((_, _) => calendarRead.Task);
        var subject = Create(boards, agenda: agenda);
        var item = new KanbanTasker.Presentation.Models.TaskCalendarItem(new TaskDto(), "Board");
        subject.SelectedDateTasks.Add(item);
        Assert.True(subject.ShowSelectedDateTaskList);
        var notifications = new List<string?>();
        subject.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);

        var refresh = subject.RefreshAsync();
        Assert.True(subject.IsLoading);
        Assert.True(subject.ShowSelectedDateLoading);
        Assert.False(subject.ShowSelectedDateTaskList);
        Assert.False(subject.ShowSelectedDateEmptyState);
        calendarRead.SetException(new InvalidOperationException("Offline"));
        await refresh;

        Assert.True(subject.HasLoadError);
        Assert.False(subject.ShowSelectedDateLoading);
        subject.SelectedDateTasks.Add(item);
        Assert.False(subject.ShowSelectedDateTaskList);
        Assert.False(subject.ShowSelectedDateEmptyState);
        Assert.Contains(nameof(subject.ShowSelectedDateTaskList), notifications);
    }
    private static TaskScheduleViewModel Create(IBoardServices boards, ITaskServices? tasks = null, IAgendaService? agenda = null)
    {
        tasks ??= Stub<ITaskServices>((_, _) => null);
        var editor = new AgendaTaskEditorViewModel(tasks, boards, null!, null!, null!, null!, null!);
        agenda ??= Stub<IAgendaService>((name, _) => name switch
        {
            "GetCalendarAsync" => Task.FromResult(new CalendarAgendaDto()),
            "GetTodayAsync" => Task.FromResult(new TodayAgendaDto()),
            _ => null
        });
        var settings = Stub<ISettingsService>((_, _) => false);
        return new TaskScheduleViewModel(boards, tasks, null!, agenda, null!, settings, editor);
    }

    private static Task<T> StartOnUiContext<T>(Func<Task<T>> start)
    {
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
            return start();
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static T Stub<T>(Func<string, object?[]?, object?> invoke) where T : class
    {
        var proxy = DispatchProxy.Create<T, ServiceProxy>();
        ((ServiceProxy)(object)proxy).Handler = invoke;
        return proxy;
    }

    public class ServiceProxy : DispatchProxy
    {
        public Func<string, object?[]?, object?> Handler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!.Name, args);
    }
}
