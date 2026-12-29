using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class MicrosoftTodoViewModelTests
{
    [Theory]
    [InlineData(false, false)] [InlineData(true, false)]
    [InlineData(false, true)] [InlineData(true, true)]
    public async Task CloudTodoHeldDestinationAdmissionRejectsChoiceOrCancelledOwner(bool bulk, bool cancel)
    {
        var task = CreateTask(DateTimeOffset.UtcNow);
        var service = FakeTodoService.Connected(task);
        service.PagedDestinations = true;
        service.ColumnPageRead = (_, _, _, _, _, _) => Task.FromResult(new PageDto<ConfiguredColumnDto>(
            [new(1, 2, "Same", 1), new(2, 2, "Same", 2)], null, "v1", 2));
        service.ColumnSelectionRead = (_, _, _) => Task.FromResult(new ConfiguredColumnSelectionDto(new(1, 2, "Same", 1), "Same", "v1", new(1, 2, "Same", 1)));
        var model = CreateViewModel(service);
        await model.LoadedCommand.ExecuteAsync(null);
        if (bulk) model.UpdateSelection(task, true);
        service.DestinationAdmissionHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new MicrosoftTodoAddOptions { WorkspaceId = 1, BoardId = 2, ColumnName = "Same" };
        var pending = bulk ? model.AddSelectedToKanbanAsync(options) : model.AddToKanbanAsync(task, options);
        Assert.True(model.IsBusy);
        if (cancel) model.CancelDestinationReads();
        else Assert.True(model.DestinationColumns.TrySelect(model.DestinationColumns.Window.Items[1]));
        service.DestinationAdmissionHeld.SetResult();
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, service.ImportCalls);
    }

    [Fact]
    public async Task CloudTodoColumnPortMapsRealSeeksAndIndependentScalarThenRetiresCancelledProof()
    {
        var task = CreateTask(DateTimeOffset.UtcNow);
        var service = FakeTodoService.Connected(task);
        service.PagedDestinations = true;
        var source = new RemoteBoardPagingTests.ColumnHttpFixture();
        using var transport = new TodoColumnHandler(source);
        var tokens = new RemoteBoardPagingTests.ColumnHeldTokens();
        var api = new KanbanApiClient(new HttpClient(new AuthHeaderHandler(tokens) { InnerHandler = transport }) { BaseAddress = new("https://paging.test/") });
        service.ColumnPageRead = (workspace, board, query, page, anchor, before) =>
            api.GetConfiguredColumnsPageAsync(workspace, board, query, page, accountAccessToken: "owner-token", anchorColumnId: anchor, beforeColumnId: before);
        service.ColumnSelectionRead = (workspace, board, name) => api.GetConfiguredColumnSelectionAsync(workspace, board, name, accountAccessToken: "owner-token");
        service.ColumnIdRead = (workspace, board, id) => api.GetConfiguredColumnByIdAsync(workspace, board, id, accountAccessToken: "owner-token");
        var model = CreateViewModel(service);
        await model.LoadedCommand.ExecuteAsync(null);
        var picker = model.DestinationColumns;
        Assert.Equal(999, picker.SelectedColumn?.Id);
        for (var iteration = 0; picker.CanLoadMore && iteration < 30; iteration++)
        { picker.CaptureViewport(picker.Window.Items.Last().Id); await picker.LoadMoreAsync(); Assert.InRange(model.ColumnOptions.Count, 1, 301); }
        Assert.Equal(1000, picker.Window.Items.Last().Id);
        for (var iteration = 0; picker.CanLoadPrevious && iteration < 30; iteration++)
        { picker.CaptureViewport(picker.Window.Items.First().Id); await picker.LoadPreviousAsync(); }
        picker.CaptureViewport(picker.Window.Items.Last().Id);
        await picker.LoadMoreAsync();
        model.ColumnSearch = "Narrow";
        await model.SearchColumnsCommand.ExecuteAsync(null);
        Assert.Equal(999, picker.SelectedColumn?.Id);
        Assert.Contains(source.Requests, uri => uri.Query.Contains("columnId=999"));
        Assert.Contains(source.Requests, uri => uri.Query.Contains("beforeColumnId="));
        Assert.Contains(source.Requests, uri => uri.Query.Contains("anchorColumnId="));
        await model.AddToKanbanAsync(task, new() { WorkspaceId = 1, BoardId = 2, ColumnName = "Column 999" });
        Assert.Equal(1, service.SingleImportCalls);
        model.CancelDestinationReads();
        await model.AddToKanbanAsync(task, new() { WorkspaceId = 1, BoardId = 2, ColumnName = "Column 999" });
        Assert.Equal(1, service.SingleImportCalls);
        Assert.False(picker.IsReady);
        Assert.Empty(picker.Window.Items);
        Assert.Equal(0, source.Writes);
    }

    private sealed class TodoColumnHandler(RemoteBoardPagingTests.ColumnHttpFixture source) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(source.Respond(request));
    }

    private sealed partial class FakeTodoService : IClientTodoDestinationWriter
    {
        public TaskCompletionSource? DestinationAdmissionHeld { get; set; }
        public async Task<RowOpResult<TaskDto>> CopyToOwnedDestinationAsync(MicrosoftTodoTaskCacheDto task,
            MicrosoftTodoAddOptions options, MicrosoftTodoImportContext owner, Action verifyDestination)
        {
            if (DestinationAdmissionHeld is not null) await DestinationAdmissionHeld.Task;
            CommitImportState(owner, verifyDestination);
            return await CopyToKanbanAsync(task, options, owner);
        }
        public async Task<MicrosoftTodoBulkResultDto> AddToOwnedDestinationAsync(IReadOnlyList<MicrosoftTodoTaskCacheDto> tasks,
            MicrosoftTodoAddOptions options, MicrosoftTodoImportContext owner, Action verifyDestination)
        {
            if (DestinationAdmissionHeld is not null) await DestinationAdmissionHeld.Task;
            CommitImportState(owner, verifyDestination);
            return await AddToKanbanAsync(tasks, options, owner);
        }
    }
}
