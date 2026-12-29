using System.Net.Http.Json;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class TaskSchedulePagingTests
{
    [Fact]
    public async Task CloudQuickColumnsUseRealForwardBackwardSeeksAndKeepOffPageChoice()
    {
        var source = new RemoteBoardPagingTests.ColumnHttpFixture();
        using var transport = new QuickColumnHandler(source);
        var tokens = new RemoteBoardPagingTests.ColumnHeldTokens();
        var api = new KanbanApiClient(new HttpClient(new AuthHeaderHandler(tokens) { InnerHandler = transport }) { BaseAddress = new("https://paging.test/") });
        var model = Create(new(), api, tokens);
        await model.RefreshAsync();
        var board = new AgendaBoardSummaryDto(2, 3, "Workspace", "Board", "", default, null, 1000);
        await model.RefreshQuickColumnsAsync(board);
        var picker = model.QuickColumnPicker;
        Assert.Equal(999, picker.SelectedColumn?.Id);
        for (var iteration = 0; picker.CanLoadMore && iteration < 30; iteration++)
        { picker.CaptureViewport(picker.Window.Items.Last().Id); await picker.LoadMoreAsync(); Assert.InRange(picker.Window.Items.Count, 1, 300); }
        Assert.Equal(1000, picker.Window.Items.Last().Id);
        for (var iteration = 0; picker.CanLoadPrevious && iteration < 30; iteration++)
        { picker.CaptureViewport(picker.Window.Items.First().Id); await picker.LoadPreviousAsync(); }
        picker.CaptureViewport(picker.Window.Items.Last().Id);
        await picker.LoadMoreAsync();
        await model.RefreshQuickColumnsAsync(board, "Narrow");
        Assert.Equal(999, picker.SelectedColumn?.Id);
        Assert.Contains(source.Requests, uri => uri.Query.Contains("columnId=999"));
        Assert.Contains(source.Requests, uri => uri.Query.Contains("beforeColumnId="));
        Assert.Contains(source.Requests, uri => uri.Query.Contains("anchorColumnId="));
        Assert.Equal(0, source.Writes);
        model.CancelAgendaReads();
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task CloudQuickCreateHeldTokenCannotUseReplacedChoiceOrAccount(bool account)
    {
        var state = new State();
        var source = new RemoteBoardPagingTests.ColumnHttpFixture { Duplicate = true };
        using var transport = new QuickColumnHandler(source);
        var tokens = new RemoteBoardPagingTests.ColumnHeldTokens();
        var api = new KanbanApiClient(new HttpClient(new AuthHeaderHandler(tokens) { InnerHandler = transport }) { BaseAddress = new("https://paging.test/") });
        var model = Create(state, api, tokens);
        await model.RefreshAsync();
        var board = new AgendaBoardSummaryDto(2, 3, "Workspace", "Board", "", default, null, 1000);
        await model.RefreshQuickColumnsAsync(board);
        tokens.Hold = true;
        var creation = model.AddTaskAsync(board, "Same", "Unsent title", "Draft notes", "High", null, null, "None");
        Assert.NotNull(tokens.Pending);
        if (account) state.Owner.ChangeAccount();
        else Assert.True(model.QuickColumnPicker.TrySelect(model.QuickColumnPicker.Window.Items[1]));
        tokens.Pending!.SetResult("owner-token");
        if (account) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => creation.WaitAsync(TimeSpan.FromSeconds(5)));
        else Assert.False(await creation.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, source.Writes);
        model.CancelAgendaReads();
    }

    private sealed class QuickColumnHandler(RemoteBoardPagingTests.ColumnHttpFixture source) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(source.Respond(request));
    }
}
