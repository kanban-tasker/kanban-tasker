using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChildWindowsTraverseOneThousandRowsBothWaysWithoutRetainingTheCatalog(bool steps)
    {
        var requests = new List<(int? Anchor, int? Before, string? Cursor)>();
        var model = PagedBoardModel(childRead: method =>
        {
            var isStep = method.Name == nameof(IClientTaskChildSession.ReadStepsPageAsync);
            if (isStep != steps) return EmptyChildPage(isStep);
            var args = TestProxy.CurrentArguments!;
            var request = Assert.IsType<PageRequest>(args[2]);
            Assert.Equal(50, request.PageSize);
            var anchor = (int?)args[5];
            var before = (int?)args[6];
            requests.Add((anchor, before, request.Cursor));
            return ChildWindowPage(steps, request, anchor, before);
        });
        await model.InitializeAsync();
        await model.EditTaskAsync(999);
        model.CurrentTask.Title = "Independent editor draft";
        model.CurrentTaskSteps.Add(new() { Title = "Unsaved checklist draft" });
        var seen = new HashSet<int>();
        var more = steps ? model.LoadMoreStepsCommand : model.LoadMoreAttachmentsCommand;
        var previous = steps ? model.LoadPreviousStepsCommand : model.LoadPreviousAttachmentsCommand;
        int[] Ids() => steps ? model.StepPages.Items.Select(row => row.Id).ToArray()
            : model.AttachmentPages.Items.Select(row => row.Id).ToArray();
        void Capture(int id) { if (steps) model.CaptureStepAnchor(id); else model.CaptureAttachmentAnchor(id); }
        for (var gesture = 0; gesture < 30; gesture++)
        {
            var ids = Ids();
            Assert.InRange(ids.Length, 1, 300);
            seen.UnionWith(ids);
            if (!more.CanExecute(null)) break;
            Capture(ids[^1]);
            await more.ExecuteAsync(null);
        }
        seen.UnionWith(Ids());
        Assert.Equal(1000, seen.Count);
        Assert.Equal(1000, steps ? model.StepPages.TotalCount : model.AttachmentPages.TotalCount);
        Assert.True(previous.CanExecute(null));
        for (var gesture = 0; gesture < 30 && previous.CanExecute(null); gesture++)
        {
            var ids = Ids();
            Capture(ids[0]);
            await previous.ExecuteAsync(null);
            Assert.InRange(Ids().Length, 1, 300);
        }
        Assert.Equal(steps ? 1 : 1000, Ids()[0]);
        Assert.False(previous.CanExecute(null));
        Assert.Contains(requests, read => read.Before is not null);
        Assert.Equal("Independent editor draft", model.CurrentTask.Title);
        Assert.Contains(model.CurrentTaskSteps, row => row.Id == 0 && row.Title == "Unsaved checklist draft");
        Assert.InRange(steps ? model.CurrentTaskSteps.Count(row => row.Id > 0) : model.CurrentTaskAttachments.Count, 1, 300);
        if (!steps) Assert.InRange(model.AttachmentItems.Count, 1, 300);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChildWindowReadFailureKeepsAcceptedRowsAndDraftButDeniedReadRetiresSavedContent(bool steps)
    {
        HttpStatusCode? failure = null;
        var model = PagedBoardModel(childRead: method =>
        {
            var isStep = method.Name == nameof(IClientTaskChildSession.ReadStepsPageAsync);
            if (isStep != steps) return EmptyChildPage(isStep);
            if (failure is { } status)
            {
                var error = new KanbanApiException(status, "Fixture failure");
                return steps ? Task.FromException<PageDto<TaskStepDto>>(error)
                    : Task.FromException<PageDto<TaskAttachmentDto>>(error);
            }
            return ChildWindowPage(steps, (PageRequest)TestProxy.CurrentArguments![2]!, null, null);
        });
        await model.InitializeAsync();
        await model.EditTaskAsync(999);
        model.CurrentTask.Title = "Keep editable draft";
        var refresh = steps ? model.RefreshStepsCommand : model.RefreshAttachmentsCommand;
        failure = HttpStatusCode.ServiceUnavailable;
        await refresh.ExecuteAsync(null);
        Assert.Equal(50, steps ? model.CurrentTaskSteps.Count : model.CurrentTaskAttachments.Count);
        Assert.Equal(1000, steps ? model.StepPages.TotalCount : model.AttachmentPages.TotalCount);
        failure = HttpStatusCode.Forbidden;
        await refresh.ExecuteAsync(null);
        Assert.Empty(steps ? model.CurrentTaskSteps.Select(row => row.Id) : model.CurrentTaskAttachments.Select(row => row.Id));
        Assert.Equal("Keep editable draft", model.CurrentTask.Title);
    }

    private static object EmptyChildPage(bool steps) => steps
        ? Task.FromResult(new PageDto<TaskStepDto>([], null, "v1", 0))
        : Task.FromResult(new PageDto<TaskAttachmentDto>([], null, "v1", 0));

    [Fact]
    public async Task ChecklistNewerUpwardScrollDuringHeldForwardReadIsNotEvicted()
    {
        var hold = false;
        var pending = new TaskCompletionSource<PageDto<TaskStepDto>>();
        Task<PageDto<TaskStepDto>>? prepared = null;
        var model = PagedBoardModel(childRead: method =>
        {
            if (method.Name != nameof(IClientTaskChildSession.ReadStepsPageAsync)) return EmptyChildPage(false);
            var args = TestProxy.CurrentArguments!;
            var page = (Task<PageDto<TaskStepDto>>)ChildWindowPage(true, (PageRequest)args[2]!, (int?)args[5], (int?)args[6]);
            if (!hold) return page;
            prepared = page;
            return pending.Task;
        });
        await model.InitializeAsync();
        await model.EditTaskAsync(999);
        for (var page = 1; page < 6; page++)
        {
            model.CaptureStepAnchor(model.StepPages.Items.Last().Id);
            await model.LoadMoreStepsCommand.ExecuteAsync(null);
        }
        Assert.Equal(300, model.StepPages.Items.Count);
        model.CaptureStepAnchor(300);
        hold = true;
        var reading = model.LoadMoreStepsCommand.ExecuteAsync(null);
        Assert.True(model.StepPages.IsLoading);
        model.CaptureStepAnchor(100);
        pending.SetResult(await prepared!);
        await reading;
        Assert.Equal(100, model.VisibleStepId);
        Assert.Contains(model.StepPages.Items, step => step.Id == 100);
        Assert.InRange(model.CurrentTaskSteps.Count, 1, 300);
        Assert.False(model.StepPages.HasError);
    }

    private static object ChildWindowPage(bool steps, PageRequest request, int? anchor, int? before)
    {
        var identities = steps ? Enumerable.Range(1, 1000).ToArray()
            : Enumerable.Range(1, 1000).Reverse().ToArray();
        var start = request.Cursor is { } cursor ? int.Parse(cursor)
            : before is int preceding ? Math.Max(0, Array.IndexOf(identities, preceding) - 50)
            : anchor is int inclusive ? Array.IndexOf(identities, inclusive) : 0;
        var count = before is int precedingId ? Array.IndexOf(identities, precedingId) - start : Math.Min(50, 1000 - start);
        var rows = identities.Skip(start).Take(count).ToArray();
        var next = before is not null ? (start > 0 ? start.ToString() : null)
            : start + count < 1000 ? (start + count).ToString() : null;
        long? total = request.Cursor is null ? 1000 : null;
        var anchored = anchor is not null || before is not null;
        return steps ? Task.FromResult(new PageDto<TaskStepDto>(rows.Select(id => new TaskStepDto
            { Id = id, TaskId = 999, Title = $"Step {id}", Position = id - 1 }).ToArray(), next, "v1", total, IsAnchoredWindow: anchored))
            : Task.FromResult(new PageDto<TaskAttachmentDto>(rows.Select(id => new TaskAttachmentDto
            { Id = id, TaskId = 999, FileName = $"Attachment {id}" }).ToArray(), next, "v1", total, IsAnchoredWindow: anchored));
    }
}

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    public async Task ChildBeforeSeekRequiresPinnedCapabilityAndAnchoredResponse(bool steps, bool supported, bool anchored)
    {
        var reads = 0;
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            var child = steps ? "step" : "attachment";
            if (request.RequestUri!.AbsolutePath.EndsWith("/capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, supported ? [$"task-{child}-before-anchors"] : []));
            reads++;
            Assert.Contains(steps ? "beforeStepId=8" : "beforeAttachmentId=8", request.RequestUri.Query);
            Assert.DoesNotContain(steps ? "anchorStepId" : "anchorAttachmentId", request.RequestUri.Query);
            Assert.Contains("cursor=older", request.RequestUri.Query);
            return steps ? Json(new PageDto<TaskStepDto>([new() { Id = 7, TaskId = 9 }], null, "v1", 100, IsAnchoredWindow: anchored))
                : Json(new PageDto<TaskAttachmentDto>([new() { Id = 7, TaskId = 9 }], null, "v1", 100, IsAnchoredWindow: anchored));
        });
        async Task Read() {
            var reader = Create(transport);
            if (steps) await reader.ReadStepsPageAsync(11, 9, new() { Cursor = "older" }, default, new(7, 1), beforeStepId: 8);
            else await reader.ReadAttachmentsPageAsync(11, 9, new() { Cursor = "older" }, default, new(7, 1), beforeAttachmentId: 8);
        }
        if (supported && anchored) await Read();
        else await Assert.ThrowsAsync<InvalidOperationException>(Read);
        Assert.Equal(supported ? 1 : 0, reads);
    }
}
