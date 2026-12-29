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
    public async Task ThousandNoteRowsRemainReachableInBothDirectionsWithoutAccumulatingOrClearingDraft()
    {
        var rows = Enumerable.Range(1, 1000).Reverse().Select(id => new TaskNoteVersionDto { Id = id, TaskId = 77 }).ToArray();
        var reads = new List<(int? Anchor, int? Before)>();
        var reader = CreateProxy<INoteTestReader>(_ =>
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
            return Task.FromResult(new PageDto<TaskNoteVersionDto>(result, next, "v1", 1000,
                IsAnchoredWindow: anchor.HasValue || before.HasValue));
        });
        var model = SummaryModel();
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        model.CurrentTask = new PresentationTask(new TaskDto { Id = 77 });
        model.IsPaneOpen = true;
        model.NoteText = "Unsent draft remains independent";
        await model.RefreshNotePagesCommand.ExecuteAsync(null);
        var seen = model.CurrentTaskNoteVersions.Select(row => row.Id).ToHashSet();
        for (var attempt = 0; attempt < 40 && model.LoadOlderNotesCommand.CanExecute(null); attempt++)
        {
            model.CaptureNoteAnchor(model.CurrentTaskNoteVersions[^10].Id);
            await model.LoadOlderNotesCommand.ExecuteAsync(null);
            Assert.InRange(model.NotePages.Items.Count, 1, 300);
            Assert.Equal(model.NotePages.Items.Select(row => row.Id), model.CurrentTaskNoteVersions.Select(row => row.Id));
            seen.UnionWith(model.CurrentTaskNoteVersions.Select(row => row.Id));
        }
        Assert.Equal(1000, seen.Count);
        Assert.Equal(1, model.CurrentTaskNoteVersions[^1].Id);
        Assert.True(model.NotePages.HasEarlierResults);
        Assert.Equal(1000, model.NotePages.TotalCount);
        for (var attempt = 0; attempt < 40 && model.LoadNewerNotesCommand.CanExecute(null); attempt++)
        {
            model.CaptureNoteAnchor(model.CurrentTaskNoteVersions[10].Id);
            await model.LoadNewerNotesCommand.ExecuteAsync(null);
            Assert.InRange(model.CurrentTaskNoteVersions.Count, 1, 300);
        }
        Assert.Equal(1000, model.CurrentTaskNoteVersions[0].Id);
        Assert.False(model.NotePages.HasEarlierResults);
        Assert.Contains(reads, read => read.Before.HasValue);
        Assert.Equal("Unsent draft remains independent", model.NoteText);
        Assert.DoesNotContain("previous position", model.NoteResultSummary);
    }

    [Fact]
    public async Task HeldNoteRefreshCannotReplaceNewerVisibleRowsAfterFastScroll()
    {
        var pending = new TaskCompletionSource<PageDto<TaskNoteVersionDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold = false;
        var rows = Enumerable.Range(1, 50).Reverse().Select(id => new TaskNoteVersionDto { Id = id, TaskId = 77 }).ToArray();
        var reader = CreateProxy<INoteTestReader>(_ => hold ? pending.Task
            : Task.FromResult(new PageDto<TaskNoteVersionDto>(rows, null, "v1", 50)));
        var model = SummaryModel();
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        model.CurrentTask = new PresentationTask(new TaskDto { Id = 77 });
        model.IsPaneOpen = true;
        await model.RefreshNotePagesCommand.ExecuteAsync(null);
        model.CaptureNoteAnchor(40);
        hold = true;
        var refresh = model.RefreshNotePagesCommand.ExecuteAsync(null);
        model.CaptureNoteAnchor(45);
        pending.SetResult(new(rows.Where(row => row.Id <= 40).ToArray(), null, "v2", 50, IsAnchoredWindow: true));
        await refresh;
        Assert.Equal(45, model.VisibleNoteId);
        Assert.Equal("v1", model.NotePages.CollectionVersion);
        Assert.Equal(rows.Select(row => row.Id), model.CurrentTaskNoteVersions.Select(row => row.Id));
    }

    [Fact]
    public async Task ChangedNoteContinuationRebasesOnceAtTheLatestVisibleRowWithoutReplayingMutation()
    {
        var reads = new List<(string? Cursor, int? Anchor)>();
        var reader = CreateProxy<INoteTestReader>(_ =>
        {
            var args = TestProxy.CurrentArguments!;
            var request = (PageRequest)args[2]!;
            var anchor = (int?)args[5];
            reads.Add((request.Cursor, anchor));
            if (request.Cursor is not null)
                return Task.FromException<PageDto<TaskNoteVersionDto>>(new KanbanApiException(
                    HttpStatusCode.Conflict, "Changed", "paging_collection_changed"));
            return Task.FromResult(new PageDto<TaskNoteVersionDto>([new() { Id = 3, TaskId = 77 }], "older",
                anchor.HasValue ? "v2" : "v1", 2, IsAnchoredWindow: anchor.HasValue));
        });
        var model = SummaryModel();
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        model.CurrentTask = new PresentationTask(new TaskDto { Id = 77 });
        model.IsPaneOpen = true;
        model.NoteText = "Do not post on read recovery";
        await model.RefreshNotePagesCommand.ExecuteAsync(null);
        model.CaptureNoteAnchor(3);
        await model.LoadOlderNotesCommand.ExecuteAsync(null);
        Assert.Equal(new (string?, int?)[] { (null, null), ("older", null), (null, 3) }, reads);
        Assert.Equal("v2", model.NotePages.CollectionVersion);
        Assert.False(model.NotePages.HasError);
        Assert.Equal(3, Assert.Single(model.CurrentTaskNoteVersions).Id);
        Assert.Equal("Do not post on read recovery", model.NoteText);
    }

    [Fact]
    public async Task TransientNoteRefreshPreservesCoherentRowsAndUnsentDraft()
    {
        var fail = false;
        var reader = CreateProxy<INoteTestReader>(_ => fail
            ? Task.FromException<PageDto<TaskNoteVersionDto>>(new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Unavailable"))
            : Task.FromResult(new PageDto<TaskNoteVersionDto>([new() { Id = 3, TaskId = 77 }], null, "v1", 1)));
        var model = SummaryModel();
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        model.CurrentTask = new PresentationTask(new TaskDto { Id = 77 });
        model.IsPaneOpen = true;
        model.NoteText = "Keep draft";
        await model.RefreshNotePagesCommand.ExecuteAsync(null);
        fail = true;
        await model.RefreshNotePagesCommand.ExecuteAsync(null);
        Assert.Equal(3, Assert.Single(model.CurrentTaskNoteVersions).Id);
        Assert.True(model.NotePages.HasError);
        Assert.Equal("Keep draft", model.NoteText);
    }
}
public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoteReverseReadRequiresCapabilityAndUsesExistingCollectionRoute(bool supported)
    {
        var reads = 0;
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("/capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100,
                    supported ? ["task-notes", "task-note-before-anchors"] : ["task-notes"]));
            reads++;
            Assert.Equal("/api/v1/workspaces/11/tasks/9/notes", request.RequestUri.AbsolutePath);
            Assert.Contains("beforeNoteVersionId=8", request.RequestUri.Query);
            Assert.DoesNotContain("anchorNoteVersionId", request.RequestUri.Query);
            return Json(new PageDto<TaskNoteVersionDto>([new() { Id = 10, TaskId = 9 }], null, "v1", 100, IsAnchoredWindow: true));
        });
        var reader = Create(transport);
        var read = reader.ReadNoteHistoryPageAsync(11, 9, new() { PageSize = 50 }, default, new(7, 1), beforeNoteVersionId: 8);
        if (supported) await read;
        else await Assert.ThrowsAsync<InvalidOperationException>(() => read);
        Assert.Equal(supported ? 1 : 0, reads);
    }
}
