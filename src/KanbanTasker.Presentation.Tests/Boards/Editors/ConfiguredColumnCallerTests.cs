using System.Net;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Fact]
    public async Task CloudSchedulerColumnRefreshSamplesNewChoiceAfterHeldCapability()
    {
        var source = new ColumnHttpFixture();
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold = false;
        using var transport = new ColumnAsyncHandler(async request =>
        {
            if (hold && request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
            { arrived.SetResult(); await released.Task; }
            return source.Respond(request);
        });
        var tokens = new ColumnHeldTokens();
        var model = CreateSchedulerEditor(transport, new(), tokens);
        await ((IAsyncRelayCommand)model.OpenOccurrenceCommand).ExecuteAsync(new ScheduleOccurrenceDto { TaskId = 8, BoardId = 2, WorkspaceId = 9 });
        hold = true;
        source.ExpectedToken = tokens.NextToken = "refreshed-owner-token";
        var refresh = model.RefreshColumnsCommand.ExecuteAsync(null);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var chosen = model.ColumnPicker.Window.Items[1];
        Assert.True(model.ColumnPicker.TrySelect(chosen));
        model.CurrentTask.Category = chosen.Name;
        released.SetResult();
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(chosen.Name, model.CurrentTask.Category);
        Assert.Equal(chosen.Id, model.ColumnPicker.SelectedColumn?.Id);
        Assert.True(model.ColumnPicker.CanUseSelection(chosen.Name));
        Assert.Equal(0, source.Writes);
        model.Deactivate();
    }

    [Fact]
    public async Task CloudSchedulerColumnRefreshSamplesNewChoiceAfterHeldToken()
    {
        var source = new ColumnHttpFixture();
        using var transport = new Handler(source.Respond);
        var tokens = new ColumnHeldTokens();
        var model = CreateSchedulerEditor(transport, new(), tokens);
        await ((IAsyncRelayCommand)model.OpenOccurrenceCommand).ExecuteAsync(new ScheduleOccurrenceDto { TaskId = 8, BoardId = 2, WorkspaceId = 9 });
        tokens.Hold = true;
        var refresh = model.RefreshColumnsCommand.ExecuteAsync(null);
        Assert.NotNull(tokens.Pending);
        var chosen = model.ColumnPicker.Window.Items[1];
        Assert.True(model.ColumnPicker.TrySelect(chosen));
        model.CurrentTask.Category = chosen.Name;
        tokens.Pending!.SetResult("owner-token");
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(chosen.Name, model.CurrentTask.Category);
        Assert.Equal(chosen.Id, model.ColumnPicker.SelectedColumn?.Id);
        Assert.True(model.ColumnPicker.CanUseSelection(chosen.Name));
        Assert.Equal(0, source.Writes);
        model.Deactivate();
    }

    [Fact]
    public async Task CloudAgendaColumnBindingKeepsExactWhitespaceLabelThroughSave()
    {
        var source = new ColumnHttpFixture { ExactLabel = " Same " };
        using var transport = new Handler(source.Respond);
        var model = CreateAgendaEditor(transport, new());
        await model.OpenAsync(new(new AgendaTaskDto { Id = 8, BoardId = 2, WorkspaceId = 3, Category = " Same " }, "Board"));
        Assert.True(model.CanEdit);
        Assert.Equal(" Same ", model.CurrentTask.Category);
        Assert.Equal(" Same ", model.SelectedCategory);
        await model.SaveCommand.ExecuteAsync(null);
        Assert.Equal(" Same ", Assert.Single(source.SavedCategories));
        Assert.Equal(" Same ", model.CurrentTask.Category);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task CloudColumnCallersReachThousandForwardAndReverseUsingCanonicalRealIds(bool scheduler)
    {
        var source = new ColumnHttpFixture();
        using var transport = new Handler(source.Respond);
        ConfiguredColumnPicker picker;
        if (scheduler)
        {
            var model = CreateSchedulerEditor(transport, new());
            await ((IAsyncRelayCommand)model.OpenOccurrenceCommand).ExecuteAsync(new ScheduleOccurrenceDto { TaskId = 8, BoardId = 2, WorkspaceId = 9 });
            Assert.True(model.IsEditorOpen);
            picker = model.ColumnPicker;
        }
        else
        {
            var model = CreateAgendaEditor(transport, new());
            await model.OpenAsync(new(new AgendaTaskDto { Id = 8, BoardId = 2, WorkspaceId = 3, Category = "Column 999" }, "Board"));
            Assert.True(model.CanEdit);
            picker = model.ColumnPicker;
        }
        Assert.Equal(999, picker.SelectedColumn?.Id);
        for (var iteration = 0; picker.CanLoadMore && iteration < 30; iteration++)
        { picker.CaptureViewport(picker.Window.Items.Last().Id); await picker.LoadMoreAsync(); Assert.InRange(picker.Window.Items.Count, 1, 300); }
        Assert.Equal(1000, picker.Window.Items.Last().Id);
        for (var iteration = 0; picker.CanLoadPrevious && iteration < 30; iteration++)
        { picker.CaptureViewport(picker.Window.Items.First().Id); await picker.LoadPreviousAsync(); }
        Assert.Equal(1, picker.Window.Items.First().Id);
        Assert.Equal(999, picker.SelectedColumn?.Id);
        picker.CaptureViewport(picker.Window.Items.Last().Id);
        await picker.LoadMoreAsync();
        Assert.Contains(source.Requests, uri => uri.Query.Contains("beforeColumnId="));
        Assert.Contains(source.Requests, uri => uri.Query.Contains("anchorColumnId="));
        Assert.All(source.Requests.Where(uri => uri.AbsolutePath.EndsWith("configured-columns")), uri => Assert.Contains("pageSize=50", uri.Query));
        Assert.Equal(0, source.Writes);
        picker.Dispose();
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task CloudColumnSaveHeldTokenRejectsNewSameLabelRealIdChoice(bool scheduler)
    {
        var source = new ColumnHttpFixture { Duplicate = true };
        using var transport = new Handler(source.Respond);
        var tokens = new ColumnHeldTokens();
        ConfiguredColumnPicker picker;
        IAsyncRelayCommand save;
        if (scheduler)
        {
            var model = CreateSchedulerEditor(transport, new(), tokens);
            await ((IAsyncRelayCommand)model.OpenOccurrenceCommand).ExecuteAsync(new ScheduleOccurrenceDto { TaskId = 8, BoardId = 2, WorkspaceId = 9 });
            picker = model.ColumnPicker;
            save = model.SaveTaskCommand;
        }
        else
        {
            var model = CreateAgendaEditor(transport, new(), tokens: tokens);
            await model.OpenAsync(new(new AgendaTaskDto { Id = 8, BoardId = 2, WorkspaceId = 3, Category = "Same" }, "Board"));
            picker = model.ColumnPicker;
            save = model.SaveCommand;
        }
        Assert.True(save.CanExecute(null));
        tokens.Hold = true;
        var pending = save.ExecuteAsync(null);
        Assert.NotNull(tokens.Pending);
        Assert.True(picker.TrySelect(picker.Window.Items[1]));
        Assert.Equal(2, picker.SelectedColumn?.Id);
        tokens.Pending!.SetResult("owner-token");
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, source.Writes);
        Assert.True(picker.IsReady);
        picker.Dispose();
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task CloudColumnSearchUsesIndependentOffPageByIdAndDeniesMismatchedDefault(bool scheduler)
    {
        var source = new ColumnHttpFixture();
        using var transport = new Handler(source.Respond);
        ConfiguredColumnPicker picker;
        IAsyncRelayCommand refresh;
        IAsyncRelayCommand save;
        if (scheduler)
        {
            var model = CreateSchedulerEditor(transport, new());
            await ((IAsyncRelayCommand)model.OpenOccurrenceCommand).ExecuteAsync(new ScheduleOccurrenceDto { TaskId = 8, BoardId = 2, WorkspaceId = 9 });
            picker = model.ColumnPicker; refresh = model.RefreshColumnsCommand; save = model.SaveTaskCommand;
            model.ColumnSearch = "Narrow";
        }
        else
        {
            var model = CreateAgendaEditor(transport, new());
            await model.OpenAsync(new(new AgendaTaskDto { Id = 8, BoardId = 2, WorkspaceId = 3, Category = "Column 999" }, "Board"));
            picker = model.ColumnPicker; refresh = model.RefreshColumnsCommand; save = model.SaveCommand;
            model.ColumnSearch = "Narrow";
        }
        await refresh.ExecuteAsync(null);
        Assert.Equal(999, picker.SelectedColumn?.Id);
        Assert.Contains(source.Requests, uri => uri.Query.Contains("columnId=999"));
        Assert.DoesNotContain(picker.Window.Items, row => row.Id == 999);
        source.WrongDefault = true;
        await refresh.ExecuteAsync(null);
        Assert.False(picker.IsReady);
        await save.ExecuteAsync(null);
        Assert.Equal(0, source.Writes);
        picker.Dispose();
    }

    internal sealed class ColumnHeldTokens : IApiAccessTokenProvider
    {
        public string NextToken { get; set; } = "owner-token";
        public bool Hold { get; set; }
        public TaskCompletionSource<string?>? Pending { get; private set; }
        public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default)
        {
            if (!Hold) return Task.FromResult<string?>(NextToken);
            Hold = false;
            Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return Pending.Task;
        }
    }

    internal sealed class ColumnHttpFixture
    {
        public string ExpectedToken { get; set; } = "owner-token";
        public List<Uri> Requests { get; } = [];
        public int Writes { get; private set; }
        public bool Duplicate { get; set; }
        public bool WrongDefault { get; set; }
        public string? ExactLabel { get; set; }
        public List<string?> SavedCategories { get; } = [];
        private ConfiguredColumnDto Row(int id) => new(id, 2, ExactLabel ?? (Duplicate ? "Same" : $"Column {id}"), id);
        public HttpResponseMessage Respond(HttpRequestMessage request)
        {
            Requests.Add(request.RequestUri!);
            Assert.Equal(ExpectedToken, request.Headers.Authorization?.Parameter);
            if (request.Method != HttpMethod.Get)
            {
                Writes++;
                using var body = System.Text.Json.JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                SavedCategories.Add(body.RootElement.GetProperty("category").GetString());
                return Json(new TaskDto { Id = 8, BoardId = 2, Category = Row(Duplicate ? 1 : 999).Name });
            }
            var uri = request.RequestUri!;
            var values = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(value => value.Split('=', 2)).ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));
            int? Number(string key) => values.TryGetValue(key, out var value) ? int.Parse(value) : null;
            switch (uri.AbsolutePath.Split('/').Last())
            {
                case "capabilities": return Json(new PagingCapabilitiesDto(1, 50, 100, ["task-metadata", "tags", "configured-columns", "configured-column-anchors"]));
                case "metadata": return Json(new TaskMetadataDto { Id = 8, BoardId = 2, Title = "Task", Category = Row(Duplicate ? 1 : 999).Name });
                case "selection":
                    var id = Number("columnId") ?? (Duplicate ? 1 : 999);
                    return Json(new ConfiguredColumnSelectionDto(Row(id), Row(1).Name, "v1", Row(WrongDefault && values.ContainsKey("columnId") ? 2 : 1)));
                case "configured-columns":
                    Assert.Equal(50, Number("pageSize"));
                    var before = Number("beforeColumnId");
                    var anchor = Number("anchorColumnId");
                    var offset = Number("cursor") ?? (before.HasValue ? Math.Max(0, before.Value - 51) : (anchor ?? 1) - 1);
                    var length = before.HasValue ? Math.Min(50, before.Value - 1 - offset) : Math.Min(50, 1000 - offset);
                    var next = before.HasValue ? offset > 0 ? Math.Max(0, offset - 50).ToString() : null
                        : offset + length < 1000 ? (offset + length).ToString() : null;
                    return Json(new PageDto<ConfiguredColumnDto>(Enumerable.Range(offset + 1, length).Select(Row).ToArray(),
                        next, "v1", values.ContainsKey("cursor") ? null : 1000, IsAnchoredWindow: anchor.HasValue || before.HasValue));
                default: throw new InvalidOperationException("Unexpected complete metadata request.");
            }
        }
    }

    private sealed class ColumnAsyncHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }
}
