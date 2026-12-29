using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Fact]
    public async Task ThousandActivityRowsRemainReachableInBothDirectionsWithoutAccumulatingOrClearingDraft()
    {
        var rows = Enumerable.Range(1, 1000).Reverse().Select(id => new TaskActivityEntryDto { Id = id, TaskId = 77 }).ToArray();
        var reads = new List<(int? Anchor, int? Before)>();
        var reader = CreateProxy<IClientBoardPageReader>(_ =>
        {
            var args = TestProxy.CurrentArguments!;
            var page = (PageRequest)args[2]!;
            var anchor = (int?)args[5];
            var before = (int?)args[6];
            reads.Add((anchor, before));
            Assert.Equal(50, page.PageSize);
            var end = before is int preceding ? Array.FindIndex(rows, row => row.Id == preceding) : rows.Length;
            var start = before.HasValue ? Math.Max(0, end - 50)
                : page.Cursor is not null ? int.Parse(page.Cursor)
                : anchor is int origin ? Array.FindIndex(rows, row => row.Id == origin) : 0;
            var result = rows.Skip(start).Take(Math.Min(50, end - start)).ToArray();
            var next = before.HasValue ? start > 0 ? start.ToString() : null
                : start + result.Length < rows.Length ? (start + result.Length).ToString() : null;
            return Task.FromResult(new PageDto<TaskActivityEntryDto>(result, next, "v1", 1000,
                IsAnchoredWindow: anchor.HasValue || before.HasValue));
        });
        var model = SummaryModel();
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        model.CurrentTask = new PresentationTask(new TaskDto { Id = 77 });
        model.IsPaneOpen = true;
        model.ActivityDraftText = "Unsent draft remains independent";
        await model.RefreshActivityPagesCommand.ExecuteAsync(null);
        var seen = model.CurrentTaskActivityEntries.Select(row => row.Id).ToHashSet();
        for (var attempt = 0; attempt < 40 && model.LoadOlderActivityCommand.CanExecute(null); attempt++)
        {
            model.CaptureActivityAnchor(model.CurrentTaskActivityEntries[^10].Id);
            await model.LoadOlderActivityCommand.ExecuteAsync(null);
            Assert.InRange(model.ActivityPages.Items.Count, 1, 300);
            Assert.Equal(model.ActivityPages.Items.Select(row => row.Id), model.CurrentTaskActivityEntries.Select(row => row.Id));
            seen.UnionWith(model.CurrentTaskActivityEntries.Select(row => row.Id));
        }
        Assert.Equal(1000, seen.Count);
        Assert.Equal(1, model.CurrentTaskActivityEntries[^1].Id);
        Assert.True(model.ActivityPages.HasEarlierResults);
        Assert.Equal(1000, model.ActivityPages.TotalCount);
        for (var attempt = 0; attempt < 40 && model.LoadNewerActivityCommand.CanExecute(null); attempt++)
        {
            model.CaptureActivityAnchor(model.CurrentTaskActivityEntries[10].Id);
            await model.LoadNewerActivityCommand.ExecuteAsync(null);
            Assert.InRange(model.CurrentTaskActivityEntries.Count, 1, 300);
        }
        Assert.Equal(1000, model.CurrentTaskActivityEntries[0].Id);
        Assert.False(model.ActivityPages.HasEarlierResults);
        Assert.Contains(reads, read => read.Before.HasValue);
        Assert.Equal("Unsent draft remains independent", model.ActivityDraftText);
        Assert.DoesNotContain("previous position", model.ActivityResultSummary);
    }

    [Fact]
    public async Task HeldActivityRefreshCannotReplaceNewerVisibleRowsAfterFastScroll()
    {
        var pending = new TaskCompletionSource<PageDto<TaskActivityEntryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold = false;
        var rows = Enumerable.Range(1, 50).Reverse().Select(id => new TaskActivityEntryDto { Id = id, TaskId = 77 }).ToArray();
        var reader = CreateProxy<IClientBoardPageReader>(_ => hold ? pending.Task
            : Task.FromResult(new PageDto<TaskActivityEntryDto>(rows, null, "v1", 50)));
        var model = SummaryModel();
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        model.CurrentTask = new PresentationTask(new TaskDto { Id = 77 });
        model.IsPaneOpen = true;
        await model.RefreshActivityPagesCommand.ExecuteAsync(null);
        model.CaptureActivityAnchor(40);
        hold = true;
        var refresh = model.RefreshActivityPagesCommand.ExecuteAsync(null);
        model.CaptureActivityAnchor(45);
        pending.SetResult(new(rows.Where(row => row.Id <= 40).ToArray(), null, "v2", 50, IsAnchoredWindow: true));
        await refresh;
        Assert.Equal(45, model.VisibleActivityId);
        Assert.Equal("v1", model.ActivityPages.CollectionVersion);
        Assert.Equal(rows.Select(row => row.Id), model.CurrentTaskActivityEntries.Select(row => row.Id));
    }

    [Fact]
    public async Task ChangedActivityContinuationRebasesOnceAtTheLatestVisibleRowWithoutReplayingMutation()
    {
        var reads = new List<(string? Cursor, int? Anchor)>();
        var reader = CreateProxy<IClientBoardPageReader>(_ =>
        {
            var args = TestProxy.CurrentArguments!;
            var request = (PageRequest)args[2]!;
            var anchor = (int?)args[5];
            reads.Add((request.Cursor, anchor));
            if (request.Cursor is not null)
                return Task.FromException<PageDto<TaskActivityEntryDto>>(new KanbanApiException(
                    HttpStatusCode.Conflict, "Changed", "paging_collection_changed"));
            return Task.FromResult(new PageDto<TaskActivityEntryDto>([new() { Id = 3, TaskId = 77 }], "older",
                anchor.HasValue ? "v2" : "v1", 2, IsAnchoredWindow: anchor.HasValue));
        });
        var model = SummaryModel();
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        model.CurrentTask = new PresentationTask(new TaskDto { Id = 77 });
        model.IsPaneOpen = true;
        model.ActivityDraftText = "Do not post on read recovery";
        await model.RefreshActivityPagesCommand.ExecuteAsync(null);
        model.CaptureActivityAnchor(3);
        await model.LoadOlderActivityCommand.ExecuteAsync(null);
        Assert.Equal(new (string?, int?)[] { (null, null), ("older", null), (null, 3) }, reads);
        Assert.Equal("v2", model.ActivityPages.CollectionVersion);
        Assert.False(model.ActivityPages.HasError);
        Assert.Equal(3, Assert.Single(model.CurrentTaskActivityEntries).Id);
        Assert.Equal("Do not post on read recovery", model.ActivityDraftText);
    }

    [Fact]
    public async Task TransientActivityRefreshPreservesCoherentRowsAndUnsentDraft()
    {
        var fail = false;
        var reader = CreateProxy<IClientBoardPageReader>(_ => fail
            ? Task.FromException<PageDto<TaskActivityEntryDto>>(new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Unavailable"))
            : Task.FromResult(new PageDto<TaskActivityEntryDto>([new() { Id = 3, TaskId = 77 }], null, "v1", 1)));
        var model = SummaryModel();
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        model.CurrentTask = new PresentationTask(new TaskDto { Id = 77 });
        model.IsPaneOpen = true;
        model.ActivityDraftText = "Keep draft";
        await model.RefreshActivityPagesCommand.ExecuteAsync(null);
        fail = true;
        await model.RefreshActivityPagesCommand.ExecuteAsync(null);
        Assert.Equal(3, Assert.Single(model.CurrentTaskActivityEntries).Id);
        Assert.True(model.ActivityPages.HasError);
        Assert.Equal("Keep draft", model.ActivityDraftText);
    }
}

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ActivityReverseReadRequiresCapabilityAndUsesExistingCollectionRoute(bool supported)
    {
        var reads = 0;
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("/capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100,
                    supported ? ["task-activity", "task-activity-before-anchors"] : ["task-activity"]));
            reads++;
            Assert.Equal("/api/v1/workspaces/11/tasks/9/activity", request.RequestUri.AbsolutePath);
            Assert.Contains("beforeActivityId=8", request.RequestUri.Query);
            Assert.DoesNotContain("anchorActivityId", request.RequestUri.Query);
            return Json(new PageDto<TaskActivityEntryDto>([new() { Id = 10, TaskId = 9 }], null, "v1", 100, IsAnchoredWindow: true));
        });
        var reader = Create(transport);
        var read = reader.ReadActivityPageAsync(11, 9, new() { PageSize = 50 }, default, new(7, 1), beforeActivityId: 8);
        if (supported) await read;
        else await Assert.ThrowsAsync<InvalidOperationException>(() => read);
        Assert.Equal(supported ? 1 : 0, reads);
    }
}
