using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class TaskScheduleQuickAddTests
{
    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(false, 3)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(true, 3)]
    public async Task ColdLocalAgendaWaitsForInitializationAndRejectsReplacementOwner(bool myPlate, int replacement)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loaded = false;
        var cloud = false;
        var generation = 3L;
        var accountId = 20;
        int? workspaceId = null;
        var captures = 0;
        var reads = 0;
        var workspace = Stub<IWorkspaceSelectionService>((name, _) => name switch
        {
            "get_IsLoaded" => loaded,
            "get_CurrentWorkspaceId" => workspaceId,
            nameof(IWorkspaceSelectionService.InitializeAsync) => Initialize(),
            _ => null
        });
        async Task Initialize()
        {
            await ready.Task;
            workspaceId = 7;
            loaded = true;
        }
        var session = Stub<IBackendSessionService>((name, _) => name switch
        {
            "get_AuthenticationGeneration" => generation,
            nameof(IBackendSessionService.GetRememberedUser) => new AuthUserDto { Id = accountId },
            _ => null
        });
        var local = Stub<IAgendaService>((name, _) =>
        {
            reads++;
            return name switch
            {
                nameof(IAgendaService.GetCalendarAsync) => Task.FromResult(new CalendarAgendaDto()),
                nameof(IAgendaService.GetTodayAsync) => Task.FromResult(new TodayAgendaDto()),
                nameof(IAgendaService.GetMyPlateAsync) => Task.FromResult(new MyPlateAgendaDto()),
                _ => throw new InvalidOperationException()
            };
        });
        var routed = Stub<ILocalAgendaReader>((name, _) => name switch
        {
            "get_UsesCloudAgendaPaging" => cloud,
            nameof(IClientLocalAgendaScopeFactory.CaptureLocalScope) => Capture(),
            _ => throw new InvalidOperationException("Ambient reads are forbidden.")
        });
        IAgendaService Capture()
        {
            Assert.True(loaded);
            Assert.Equal(7, workspaceId);
            captures++;
            return local;
        }
        var boards = Stub<IBoardServices>((_, _) => new List<BoardDto>());
        var tasks = Stub<ITaskServices>((_, _) => null);
        var settings = Stub<ISettingsService>((_, _) => false);
        var editor = Create(boards).TaskEditor;
        var today = new TaskScheduleViewModel(boards, tasks, null!, routed, null!, settings, editor, session, workspace);
        var plate = new MyPlateViewModel(boards, tasks, routed, settings, editor, session, workspace);
        var operation = myPlate ? plate.RefreshAsync() : today.RefreshAsync();
        Assert.False(operation.IsCompleted);
        Assert.Equal(0, captures);
        Assert.Equal(0, reads);
        cloud = replacement == 1;
        if (replacement == 2) generation++;
        if (replacement == 3) accountId++;
        ready.SetResult();
        await operation;
        Assert.Equal(replacement == 0 ? 1 : 0, captures);
        Assert.Equal(replacement == 0 ? (myPlate ? 1 : 2) : 0, reads);
        Assert.Empty(myPlate ? plate.LoadErrorMessage : today.LoadErrorMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TodayRetainsCapturedAgendaAndDoesNotReadReplacementMode(bool changeMode)
    {
        var cloud = false;
        var captures = 0;
        var todayReads = 0;
        var local = Stub<IAgendaService>((name, _) => name switch
        {
            nameof(IAgendaService.GetCalendarAsync) => Calendar(),
            nameof(IAgendaService.GetTodayAsync) => Today(),
            _ => throw new InvalidOperationException()
        });
        Task<CalendarAgendaDto> Calendar()
        {
            cloud = changeMode;
            return Task.FromResult(new CalendarAgendaDto());
        }
        Task<TodayAgendaDto> Today() { todayReads++; return Task.FromResult(new TodayAgendaDto()); }
        var routed = Stub<ILocalAgendaReader>((name, _) => name switch
        {
            "get_UsesCloudAgendaPaging" => cloud,
            nameof(IClientLocalAgendaScopeFactory.CaptureLocalScope) => Capture(),
            _ => throw new InvalidOperationException("Ambient agenda reads are forbidden.")
        });
        IAgendaService Capture() { captures++; return local; }
        var model = Create(Stub<IBoardServices>((_, _) => new List<BoardDto>()), agenda: routed);
        await model.RefreshAsync();
        Assert.Equal(1, captures);
        Assert.Equal(changeMode ? 0 : 1, todayReads);
        Assert.Empty(model.LoadErrorMessage);
    }

    [Fact]
    public async Task MyPlateCannotPublishLocalSnapshotAfterCloudModeReplacesIt()
    {
        var cloud = false;
        var local = Stub<IAgendaService>((_, _) =>
        {
            cloud = true;
            return Task.FromResult(new MyPlateAgendaDto { Tasks = [new() { Id = 44, BoardId = 7, Title = "Old local data" }] });
        });
        var routed = Stub<ILocalAgendaReader>((name, _) => name switch
        {
            "get_UsesCloudAgendaPaging" => cloud,
            nameof(IClientLocalAgendaScopeFactory.CaptureLocalScope) => local,
            _ => throw new InvalidOperationException("Ambient agenda reads are forbidden.")
        });
        var boards = Stub<IBoardServices>((_, _) => new List<BoardDto>());
        var model = new MyPlateViewModel(boards, Stub<ITaskServices>((_, _) => null), routed,
            Stub<ISettingsService>((_, _) => false), Create(boards).TaskEditor);
        await model.RefreshAsync();
        Assert.Empty(model.Tasks);
        Assert.Empty(model.LoadErrorMessage);
    }

    public interface ILocalAgendaReader : IAgendaService, IClientLocalAgendaScopeFactory, IClientAgendaPageReader { }
}
