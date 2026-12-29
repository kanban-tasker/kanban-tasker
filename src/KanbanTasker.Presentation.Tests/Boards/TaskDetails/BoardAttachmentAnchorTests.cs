using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Fact]
    public async Task StaleAttachmentContinuationRestartsAtVisibleRowOnlyOnce()
    {
        var anchors = new List<int?>();
        var version = "v1";
        var model = PagedBoardModel(childRead: method =>
        {
            if (method.Name == nameof(IClientTaskChildSession.ReadStepsPageAsync))
                return Task.FromResult(new PageDto<TaskStepDto>([], null, version, 0));
            var page = (PageRequest)TestProxy.CurrentArguments![2]!;
            var anchor = (int?)TestProxy.CurrentArguments[5];
            anchors.Add(anchor);
            return page.Cursor is not null
                ? Task.FromException<PageDto<TaskAttachmentDto>>(new KanbanApiException(HttpStatusCode.Conflict, "Changed", "paging_collection_changed"))
                : Task.FromResult(new PageDto<TaskAttachmentDto>([new() { Id = 8, TaskId = 999 }], "older", version, 500,
                    IsAnchoredWindow: anchor is not null));
        });
        await model.InitializeAsync();
        await model.EditTaskAsync(999);
        model.CaptureAttachmentAnchor(8);
        version = "v2";
        await model.LoadMoreAttachmentsCommand.ExecuteAsync(null);
        Assert.Equal([null, null, 8], anchors);
        Assert.Single(model.CurrentTaskAttachments);
        await model.LoadMoreAttachmentsCommand.ExecuteAsync(null);
        Assert.True(model.AttachmentPages.RequiresRefresh);
        Assert.Equal(4, anchors.Count);
    }

    [Fact]
    public async Task AttachmentRefreshUsesVisibleAnchorButContinuationKeepsCursorAnchor()
    {
        var anchors = new List<int?>();
        var version = "v1";
        var model = PagedBoardModel(childRead: method =>
        {
            if (method.Name == nameof(IClientTaskChildSession.ReadStepsPageAsync))
                return Task.FromResult(new PageDto<TaskStepDto>([], null, version, 0));
            var page = (PageRequest)TestProxy.CurrentArguments![2]!;
            var anchor = (int?)TestProxy.CurrentArguments[5];
            anchors.Add(anchor);
            return Task.FromResult(new PageDto<TaskAttachmentDto>(page.Cursor is null
                ? [new() { Id = 8, TaskId = 999 }, new() { Id = 7, TaskId = 999 }]
                : [new() { Id = 6, TaskId = 999 }], page.Cursor is null ? "older" : null,
                version, 500, IsAnchoredWindow: anchor is not null));
        });
        await model.InitializeAsync();
        await model.EditTaskAsync(999);
        model.CurrentTask.Title = "Unsent draft";
        model.CaptureAttachmentAnchor(8);
        version = "v2";
        var restored = 0;
        model.AttachmentWindowChanged += (_, _) => restored++;
        await model.RefreshAttachmentsCommand.ExecuteAsync(null);
        Assert.Equal(8, anchors.Last());
        Assert.Equal(1, restored);
        model.CaptureAttachmentAnchor(7);
        await model.LoadMoreAttachmentsCommand.ExecuteAsync(null);
        Assert.Equal(8, anchors.Last());
        Assert.Equal(1, restored);
        Assert.Equal("Unsent draft", model.CurrentTask.Title);
        Assert.DoesNotContain("previous position", model.AttachmentPageSummary);
        Assert.True(model.LoadPreviousAttachmentsCommand.CanExecute(null));
        await model.StartOfAttachmentsCommand.ExecuteAsync(null);
        Assert.Null(anchors.Last());
    }

    [Fact]
    public async Task MissingAttachmentAnchorClearsSavedRowsButPreservesDraftAndOffersStart()
    {
        var denied = false;
        var anchors = new List<int?>();
        var model = PagedBoardModel(childRead: method =>
        {
            if (method.Name == nameof(IClientTaskChildSession.ReadStepsPageAsync))
                return Task.FromResult(new PageDto<TaskStepDto>([], null, "v1", 0));
            anchors.Add((int?)TestProxy.CurrentArguments![5]);
            return denied ? Task.FromException<PageDto<TaskAttachmentDto>>(
                new KanbanApiException(HttpStatusCode.NotFound, "Unavailable", "paging_resource_not_found"))
                : Task.FromResult(new PageDto<TaskAttachmentDto>([new() { Id = 8, TaskId = 999 }], null, "v1", 1));
        });
        await model.InitializeAsync();
        await model.EditTaskAsync(999);
        model.CaptureAttachmentAnchor(8);
        model.CurrentTask.Title = "Unsent draft";
        denied = true;
        await model.RefreshAttachmentsCommand.ExecuteAsync(null);
        Assert.Empty(model.CurrentTaskAttachments);
        Assert.True(model.AttachmentPages.IsAccessDenied);
        Assert.Equal("Unsent draft", model.CurrentTask.Title);
        Assert.True(model.StartOfAttachmentsCommand.CanExecute(null));
        denied = false;
        await model.StartOfAttachmentsCommand.ExecuteAsync(null);
        Assert.Null(anchors.Last());
        Assert.Single(model.CurrentTaskAttachments);
    }

    [Fact]
    public async Task LateAttachmentRefreshCannotRestoreAnotherTaskEditor()
    {
        Task<PageDto<TaskAttachmentDto>> response = Task.FromResult(new PageDto<TaskAttachmentDto>(
            [new() { Id = 8, TaskId = 999 }], null, "v1", 1));
        var model = PagedBoardModel(childRead: method => method.Name == nameof(IClientTaskChildSession.ReadStepsPageAsync)
            ? Task.FromResult(new PageDto<TaskStepDto>([], null, "v1", 0)) : response);
        await model.InitializeAsync();
        await model.EditTaskAsync(999);
        model.CaptureAttachmentAnchor(8);
        var pending = new TaskCompletionSource<PageDto<TaskAttachmentDto>>();
        response = pending.Task;
        var restored = 0;
        model.AttachmentWindowChanged += (_, _) => restored++;
        var read = model.RefreshAttachmentsCommand.ExecuteAsync(null);
        model.NewTask("Open");
        model.CurrentTask.Title = "New task draft";
        pending.SetResult(new([new() { Id = 8, TaskId = 999 }], null, "v2", 1, IsAnchoredWindow: true));
        await read;
        Assert.Empty(model.CurrentTaskAttachments);
        Assert.Equal("New task draft", model.CurrentTask.Title);
        Assert.Equal(0, restored);
    }
}

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AttachmentAnchorUsesPinnedCapabilityAndCursorScope(bool supported)
    {
        var reads = 0;
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("/capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, supported ? ["task-attachment-anchors"] : ["task-attachments"]));
            reads++;
            Assert.Contains("anchorAttachmentId=8", request.RequestUri.Query);
            Assert.Contains("cursor=older", request.RequestUri.Query);
            return Json(new PageDto<TaskAttachmentDto>([new() { Id = 7, TaskId = 9 }], null, "v1", 100, IsAnchoredWindow: true));
        });
        var read = Create(transport).ReadAttachmentsPageAsync(11, 9, new() { Cursor = "older" }, default, new(7, 1), 8);
        if (supported) Assert.True((await read).IsAnchoredWindow);
        else await Assert.ThrowsAsync<InvalidOperationException>(() => read);
        Assert.Equal(supported ? 1 : 0, reads);
    }
}
