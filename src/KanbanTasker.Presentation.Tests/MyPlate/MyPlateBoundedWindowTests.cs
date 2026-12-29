using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class MyPlatePagingTests
{
    [Fact]
    public async Task LargeCloudMyPlateTraversesBothDirectionsWithoutRetainingEveryTask()
    {
        var state = new Fixture { Read = ReadThousandTasks };
        var model = Create(state);
        await model.RefreshAsync();
        var forwardReads = 0;
        while (model.TaskPages.HasMore && forwardReads++ < 60)
        {
            model.CaptureVisibleTask(model.Tasks[Math.Max(0, model.Tasks.Count - 20)].Task.Id);
            await model.LoadMoreTasksCommand.ExecuteAsync(null);
            Assert.InRange(model.Tasks.Count, 1, 300);
            Assert.Equal(model.Tasks.Count, model.TaskPages.Items.Count);
            Assert.Equal(1000, model.TaskPages.TotalCount);
        }
        Assert.False(model.TaskPages.HasMore);
        Assert.Equal(1000, model.Tasks.Last().Task.Id);
        Assert.True(model.Tasks.First().Task.Id > 1);
        var backwardReads = 0;
        while (model.TaskPages.HasEarlierResults && backwardReads++ < 60)
        {
            model.CaptureVisibleTask(model.Tasks[Math.Min(10, model.Tasks.Count - 1)].Task.Id);
            await model.LoadPreviousTasksCommand.ExecuteAsync(null);
            Assert.InRange(model.Tasks.Count, 1, 300);
        }
        Assert.False(model.TaskPages.HasEarlierResults);
        Assert.Equal(1, model.Tasks.First().Task.Id);
        Assert.Equal(0, state.LegacyReads);
        Assert.Contains(state.Requests, request => request.Query.BeforeTaskId is not null);
        Assert.All(state.Requests, request => Assert.Equal(50, request.Page.PageSize));
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task HeldForwardReadUsesLatestVisibleTaskAndKeepsIndependentDraft()
    {
        var state = new Fixture { Read = ReadThousandTasks };
        var model = Create(state);
        await model.RefreshAsync();
        while (model.Tasks.Count < 300)
            await model.LoadMoreTasksCommand.ExecuteAsync(null);
        await model.OpenTaskAsync(model.Tasks[0]);
        var draft = model.TaskEditor.CurrentTask;
        draft.Title = "Unsent independent draft";
        model.CaptureVisibleTask(280);
        var held = new TaskCompletionSource<PageDto<AgendaTaskDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        state.Read = (_, _) => held.Task;
        var loading = model.LoadMoreTasksCommand.ExecuteAsync(null);
        model.CaptureVisibleTask(70);
        held.SetResult(new(Enumerable.Range(301, 50).Select(Row).ToArray(), "351", "v1", 1000));
        await loading.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(70, model.VisibleTaskId);
        Assert.Contains(model.Tasks, row => row.Task.Id == 70);
        Assert.InRange(model.Tasks.Count, 1, 300);
        Assert.Same(draft, model.TaskEditor.CurrentTask);
        Assert.Equal("Unsent independent draft", draft.Title);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task SameQueryRefreshRetainsCoherentRowsDuringReadAndTransientFailure()
    {
        var state = new Fixture { Read = ReadThousandTasks };
        var model = Create(state);
        await model.RefreshAsync();
        model.CaptureVisibleTask(20);
        var oldRows = model.Tasks.ToArray();
        var held = new TaskCompletionSource<PageDto<AgendaTaskDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        state.Read = (_, _) => held.Task;
        var refresh = model.RefreshTasksCommand.ExecuteAsync(null);
        Assert.Equal(oldRows, model.Tasks);
        Assert.False(model.IsLoading);
        Assert.True(model.ShowTaskList);
        held.SetException(new KanbanApiException(HttpStatusCode.ServiceUnavailable, "unavailable"));
        await refresh.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(oldRows, model.Tasks);
        Assert.Equal(1000, model.TaskPages.TotalCount);
        Assert.True(model.HasLoadError);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task HeldAnchoredRefreshCannotReplaceNewUpwardIntentOrRebindOldContinuation()
    {
        var state = new Fixture { Read = ReadThousandTasks };
        var model = Create(state);
        await model.RefreshAsync();
        while (model.Tasks.Count < 300) await model.LoadMoreTasksCommand.ExecuteAsync(null);
        model.CaptureVisibleTask(250);
        var oldRows = model.Tasks.ToArray();
        var held = new TaskCompletionSource<PageDto<AgendaTaskDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requested = false;
        state.Read = async (query, page) =>
        {
            if (!requested) { requested = true; Assert.Equal(250, query.AnchorTaskId); return await held.Task; }
            return (await ReadThousandTasks(query, page)) with { CollectionVersion = "v2" };
        };
        var refresh = model.RefreshTasksCommand.ExecuteAsync(null);
        model.CaptureVisibleTask(10);
        held.SetResult(new(Enumerable.Range(250, 50).Select(Row).ToArray(), "300", "v2", 1000, IsAnchoredWindow: true));
        await refresh.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(10, model.VisibleTaskId);
        Assert.Equal(oldRows, model.Tasks);
        Assert.Equal("v1", model.TaskPages.CollectionVersion);
        model.CaptureVisibleTask(280);
        state.Read = ReadThousandTasks;
        await model.LoadMoreTasksCommand.ExecuteAsync(null);
        Assert.Null(state.Requests.Last().Query.AnchorTaskId);
        Assert.Equal("301", state.Requests.Last().Page.Cursor);
        Assert.InRange(model.Tasks.Count, 1, 300);
        model.CancelAgendaReads();
    }

    [Fact]
    public async Task RefreshCanRemoveAnUnchangedVisibleRowThatLegitimatelyLeftTheQuery()
    {
        using var window = new ReversibleTaskWindowCollection<AgendaTaskDto>(row => row.Id);
        var rows = Enumerable.Range(1, 50).Select(Row).ToArray();
        var version = "v1";
        window.Reset((_, _) => Task.FromResult(new PageDto<AgendaTaskDto>(rows, null, version, rows.Length)),
            () => true, () => new(20, new HashSet<int>()));
        await window.LoadMoreAsync();
        rows = Enumerable.Range(1, 51).Where(id => id != 20).Select(Row).ToArray();
        version = "v2";
        await window.RefreshAsync();
        Assert.DoesNotContain(window.Items, row => row.Id == 20);
        Assert.Equal("v2", window.CollectionVersion);
        Assert.Equal(51, window.Items.Last().Id);
    }

    private static Task<PageDto<AgendaTaskDto>> ReadThousandTasks(AgendaQuery query, PageRequest page)
    {
        var before = query.BeforeTaskId;
        var start = before is int predecessor ? Math.Max(1, predecessor - 50)
            : page.Cursor is { } cursor ? int.Parse(cursor) : query.AnchorTaskId ?? 1;
        var end = before is int upper ? upper - 1 : Math.Min(1000, start + 49);
        var rows = end < start ? [] : Enumerable.Range(start, end - start + 1).Select(Row).ToArray();
        var next = before.HasValue ? start > 1 ? $"before:{start}" : null : end < 1000 ? (end + 1).ToString() : null;
        return Task.FromResult(new PageDto<AgendaTaskDto>(rows, next, "v1", 1000,
            IsAnchoredWindow: query.AnchorTaskId.HasValue || before.HasValue));
    }
}
