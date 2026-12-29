using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class MyPlatePagingTests
{
    [Fact]
    public async Task RemovedAnchorClearsCachedRowsAndExplicitStartRecoversWithoutThatAnchor()
    {
        var state = new Fixture();
        var model = Create(state);
        await model.RefreshAsync();
        model.CaptureVisibleTask(1);
        state.First = Task.FromException<PageDto<AgendaTaskDto>>(
            new KanbanApiException(HttpStatusCode.NotFound, "Unavailable", "paging_resource_not_found"));
        await model.RefreshTasksCommand.ExecuteAsync(null);
        Assert.True(model.TaskPages.IsAccessDenied);
        Assert.Empty(model.Tasks);
        Assert.True(model.StartOfTasksCommand.CanExecute(null));
        state.First = Task.FromResult(new PageDto<AgendaTaskDto>([Row(7)], null, "v2", 1));
        await model.StartOfTasksCommand.ExecuteAsync(null);
        Assert.Null(state.Anchors.Last());
        Assert.Equal(7, Assert.Single(model.Tasks).Task.Id);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task RefreshUsesVisibleAnchorAndContinuationKeepsItsOriginalAnchor()
    {
        var state = new Fixture();
        var model = Create(state);
        await model.RefreshAsync();
        model.CaptureVisibleTask(1);
        state.First = Task.FromResult(new PageDto<AgendaTaskDto>([Row(1), Row(7)], "next", "v2", 200, IsAnchoredWindow: true));
        var restored = 0;
        model.TaskWindowChanged += (_, _) => restored++;
        await model.RefreshTasksCommand.ExecuteAsync(null);
        Assert.Equal(1, state.Anchors.Last());
        Assert.Contains("previous position", model.TaskResultSummary);
        Assert.Equal(1, restored);
        model.CaptureVisibleTask(7);
        state.Next = Task.FromResult(new PageDto<AgendaTaskDto>([Row(99)], null, "v2", IsAnchoredWindow: true));
        await model.LoadMoreTasksCommand.ExecuteAsync(null);
        Assert.Equal(1, state.Anchors.Last());
        Assert.Equal(1, restored);
        await model.StartOfTasksCommand.ExecuteAsync(null);
        Assert.Null(state.Anchors.Last());
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task StaleContinuationRecoversAtVisibleTaskOnlyOnceAndQueryChangeClearsAnchor()
    {
        var state = new Fixture();
        var model = Create(state);
        await model.RefreshAsync();
        model.CaptureVisibleTask(1);
        state.First = Task.FromResult(new PageDto<AgendaTaskDto>([Row(1)], "more", "v2", 200, IsAnchoredWindow: true));
        state.Next = Task.FromException<PageDto<AgendaTaskDto>>(new KanbanApiException(HttpStatusCode.Conflict, "Changed", "paging_collection_changed"));
        await model.LoadMoreTasksCommand.ExecuteAsync(null);
        Assert.Equal([null, null, 1], state.Anchors);
        Assert.Equal(1, Assert.Single(model.Tasks).Task.Id);
        await model.LoadMoreTasksCommand.ExecuteAsync(null);
        Assert.Equal(4, state.Anchors.Count);
        Assert.True(model.TaskPages.RequiresRefresh);
        model.Query = "different";
        Assert.Null(state.Anchors.Last());
        model.CancelAgendaReads();
    }
}

public sealed partial class TaskSchedulePagingTests
{
    [Fact]
    public async Task TodayAndSelectedDayKeepIndependentAnchorsAndDateChangeResetsOnlyDate()
    {
        var state = new State();
        var model = Create(state);
        await model.RefreshAsync();
        model.CaptureTodayTaskAnchor(9);
        model.CaptureDateTaskAnchor(1);
        await model.RefreshAsync();
        Assert.Equal(9, state.Requests.Last(request => request.Section == "today-due").Query.AnchorTaskId);
        Assert.Equal(1, state.Requests.Last(request => request.Section == "calendar").Query.AnchorTaskId);
        model.SelectedDate = model.SelectedDate.AddDays(1);
        Assert.Null(state.Requests.Last(request => request.Section == "calendar").Query.AnchorTaskId);
        await model.StartOfTodayCommand.ExecuteAsync(null);
        Assert.Null(state.Requests.Last(request => request.Section == "today-due").Query.AnchorTaskId);
        model.CancelAgendaReads();
    }
}

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AgendaAdapterPreservesAnchorAndRequiresExplicitSupport(bool supported)
    {
        var reads = 0;
        using var transport = new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, supported ? ["agenda-tasks", "agenda-task-anchors"] : ["agenda-tasks"]));
            reads++;
            Assert.Contains("anchorTaskId=777", request.RequestUri.Query);
            return Json(new PageDto<AgendaTaskDto>([new() { Id = 777 }], null, "v1", 200, IsAnchoredWindow: true));
        });
        var operation = CreateAgenda(transport).ReadTasksPageAsync("my-plate", new() { AnchorTaskId = 777 }, new(), default, new(7, 1));
        if (supported) Assert.True((await operation).IsAnchoredWindow);
        else await Assert.ThrowsAsync<InvalidOperationException>(() => operation);
        Assert.Equal(supported ? 1 : 0, reads);
    }
}
