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
    public async Task ChecklistAnchorPreservesContinuationAndPendingUnsavedRows()
    {
        var anchors = new List<int?>();
        var version = "v1";
        var model = PagedBoardModel(childRead: method =>
        {
            if (method.Name != nameof(IClientTaskChildSession.ReadStepsPageAsync))
                return Task.FromResult(new PageDto<TaskAttachmentDto>([], null, version, 0));
            var page = (PageRequest)TestProxy.CurrentArguments![2]!;
            var anchor = (int?)TestProxy.CurrentArguments[5];
            anchors.Add(anchor);
            return Task.FromResult(new PageDto<TaskStepDto>(page.Cursor is null
                ? [new() { Id = 1, TaskId = 999 }, new() { Id = 2, TaskId = 999 }]
                : [new() { Id = 3, TaskId = 999 }], page.Cursor is null ? "next" : null, version, 500,
                IsAnchoredWindow: anchor is not null));
        });
        await model.InitializeAsync();
        await model.EditTaskAsync(999);
        model.CurrentTaskSteps.Add(new() { Title = "Pending unsaved row" });
        model.CaptureStepAnchor(1);
        version = "v2";
        var restores = 0;
        model.StepWindowChanged += (_, _) => restores++;
        await model.RefreshStepsCommand.ExecuteAsync(null);
        Assert.Equal(1, anchors.Last());
        model.CaptureStepAnchor(2);
        await model.LoadMoreStepsCommand.ExecuteAsync(null);
        Assert.Equal(1, anchors.Last());
        Assert.Equal(1, restores);
        Assert.Contains(model.CurrentTaskSteps, row => row.Id == 0 && row.Title == "Pending unsaved row");
        Assert.DoesNotContain("previous position", model.StepPageSummary);
        Assert.True(model.LoadPreviousStepsCommand.CanExecute(null));
        await model.StartOfStepsCommand.ExecuteAsync(null);
        Assert.Null(anchors.Last());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoteAndActivityWindowsBindAnchorsAndRecoverFromMissingAnchors(bool notes)
    {
        var anchors = new List<int?>();
        var denied = false;
        var reader = CreateProxy<INoteTestReader>(_ =>
        {
            var page = (PageRequest)TestProxy.CurrentArguments![2]!;
            var anchor = (int?)TestProxy.CurrentArguments[5];
            anchors.Add(anchor);
            var id = page.Cursor is null ? 3 : 2;
            var next = page.Cursor is null ? "older" : null;
            var failure = new KanbanApiException(HttpStatusCode.NotFound, "Unavailable", "paging_resource_not_found");
            if (notes)
                return denied ? Task.FromException<PageDto<TaskNoteVersionDto>>(failure)
                    : Task.FromResult(new PageDto<TaskNoteVersionDto>([new() { Id = id, TaskId = 77 }], next, "v1", 100, IsAnchoredWindow: anchor is not null));
            return denied ? Task.FromException<PageDto<TaskActivityEntryDto>>(failure)
                : Task.FromResult(new PageDto<TaskActivityEntryDto>([new() { Id = id, TaskId = 77 }], next, "v1", 100, IsAnchoredWindow: anchor is not null));
        });
        var model = SummaryModel();
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        model.CurrentTask = new PresentationTask(new TaskDto { Id = 77 });
        model.IsPaneOpen = true;
        model.NoteText = "Unsaved note";
        model.ActivityDraftText = "Unsent activity";
        var refresh = notes ? model.RefreshNotePagesCommand : model.RefreshActivityPagesCommand;
        var more = notes ? model.LoadOlderNotesCommand : model.LoadOlderActivityCommand;
        var start = notes ? model.StartOfNotesCommand : model.StartOfActivityCommand;
        await refresh.ExecuteAsync(null);
        if (notes) model.CaptureNoteAnchor(3); else model.CaptureActivityAnchor(3);
        await refresh.ExecuteAsync(null);
        Assert.Equal(3, anchors.Last());
        await more.ExecuteAsync(null);
        Assert.Equal(3, anchors.Last());
        denied = true;
        await refresh.ExecuteAsync(null);
        if (notes) Assert.Empty(model.CurrentTaskNoteVersions); else Assert.Empty(model.CurrentTaskActivityEntries);
        Assert.Equal("Unsaved note", model.NoteText);
        Assert.Equal("Unsent activity", model.ActivityDraftText);
        Assert.True(start.CanExecute(null));
        denied = false;
        await start.ExecuteAsync(null);
        Assert.Null(anchors.Last());
    }
}

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ForeignTaskHistoryResponseCannotPopulateTheCurrentEditor(bool notes)
    {
        using var transport = new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, ["task-notes", "task-activity"]));
            return notes ? Json(new PageDto<TaskNoteVersionDto>([new() { Id = 8, TaskId = 999 }], null, "v1", 1))
                : Json(new PageDto<TaskActivityEntryDto>([new() { Id = 8, TaskId = 999 }], null, "v1", 1));
        });
        var reader = Create(transport);
        await Assert.ThrowsAsync<InvalidOperationException>(() => notes
            ? reader.ReadNoteHistoryPageAsync(11, 9, new(), default, new(7, 1))
            : (Task)reader.ReadActivityPageAsync(11, 9, new(), default, new(7, 1)));
    }

    [Theory]
    [InlineData("steps", true)]
    [InlineData("steps", false)]
    [InlineData("notes", true)]
    [InlineData("notes", false)]
    [InlineData("activity", true)]
    [InlineData("activity", false)]
    public async Task TaskChildAnchorsRequireCapabilitiesAndPinOwnerAndQuery(string kind, bool supported)
    {
        var (capability, parameter) = kind switch
        {
            "steps" => ("task-step-anchors", "anchorStepId"),
            "notes" => ("task-note-anchors", "anchorNoteVersionId"),
            _ => ("task-activity-anchors", "anchorActivityId")
        };
        var reads = 0;
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("/capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, supported ? ["task-notes", "task-activity", capability] : ["task-notes", "task-activity"]));
            reads++;
            Assert.Contains(parameter + "=8", request.RequestUri.Query);
            Assert.Contains("cursor=older", request.RequestUri.Query);
            return kind switch
            {
                "steps" => Json(new PageDto<TaskStepDto>([new() { Id = 7, TaskId = 9 }], null, "v1", 100, IsAnchoredWindow: true)),
                "notes" => Json(new PageDto<TaskNoteVersionDto>([new() { Id = 7, TaskId = 9 }], null, "v1", 100, IsAnchoredWindow: true)),
                _ => Json(new PageDto<TaskActivityEntryDto>([new() { Id = 7, TaskId = 9 }], null, "v1", 100, IsAnchoredWindow: true))
            };
        });
        var reader = Create(transport);
        Task read = kind switch
        {
            "steps" => reader.ReadStepsPageAsync(11, 9, new() { Cursor = "older" }, default, new(7, 1), 8),
            "notes" => reader.ReadNoteHistoryPageAsync(11, 9, new() { Cursor = "older" }, default, new(7, 1), 8),
            _ => reader.ReadActivityPageAsync(11, 9, new() { Cursor = "older" }, default, new(7, 1), 8)
        };
        if (supported) await read;
        else await Assert.ThrowsAsync<InvalidOperationException>(() => read);
        Assert.Equal(supported ? 1 : 0, reads);
    }
}
