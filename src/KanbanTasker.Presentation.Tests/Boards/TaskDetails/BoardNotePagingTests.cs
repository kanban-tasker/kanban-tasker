using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    public interface INoteTestReader : IClientBoardPageReader, IClientTaskHistoryPageReader;

    [Fact]
    public async Task NoteHistoryPagesPreserveCurrentNoteDraft()
    {
        var reader = CreateProxy<INoteTestReader>(method =>
        {
            Assert.Equal("ReadNoteHistoryPageAsync", method.Name);
            var page = (PageRequest)TestProxy.CurrentArguments![2]!;
            return Task.FromResult(page.Cursor is null
                ? new PageDto<TaskNoteVersionDto>([new() { Id = 3, TaskId = 77, Version = 3 }], "older", "v1", 2)
                : new PageDto<TaskNoteVersionDto>([new() { Id = 2, TaskId = 77, Version = 2 }], null, "v1"));
        });
        var model = SummaryModel();
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        model.CurrentTask = new PresentationTask(new TaskDto { Id = 77 });
        model.IsPaneOpen = true;
        model.NoteText = "Unsaved note text";
        await model.RefreshNotePagesCommand.ExecuteAsync(null);
        await model.LoadOlderNotesCommand.ExecuteAsync(null);
        Assert.Equal([3, 2], model.CurrentTaskNoteVersions.Select(note => note.Id));
        Assert.Equal("Unsaved note text", model.NoteText);
        Assert.Contains("of 2 note versions", model.NoteResultSummary);
    }

    [Fact]
    public async Task ClosedEditorDiscardsLateNoteHistory()
    {
        var delayed = new TaskCompletionSource<PageDto<TaskNoteVersionDto>>();
        var reader = CreateProxy<INoteTestReader>(_ => delayed.Task);
        var model = SummaryModel();
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        model.CurrentTask = new PresentationTask(new TaskDto { Id = 77 });
        model.IsPaneOpen = true;
        var read = model.RefreshNotePagesCommand.ExecuteAsync(null);
        model.IsPaneOpen = false;
        delayed.SetResult(new([new() { Id = 2, TaskId = 77 }], null, "v1", 1));
        await read;
        Assert.Empty(model.CurrentTaskNoteVersions);
    }

    [Fact]
    public async Task NoteHistoryCannotPublishThroughAReplacementOwnerWithTheSameTaskId()
    {
        var pending = new TaskCompletionSource<PageDto<TaskNoteVersionDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = SummaryModel();
        model.ConfigureCloudPaging(CreateProxy<INoteTestReader>(_ => pending.Task), 11, new(7, 1), () => true, action => action());
        model.CurrentTask = new PresentationTask(new TaskDto { Id = 77 });
        model.IsPaneOpen = true;
        var read = model.RefreshNotePagesCommand.ExecuteAsync(null);
        var replacementCommits = 0;
        model.ConfigureCloudPaging(CreateProxy<INoteTestReader>(_ => throw new InvalidOperationException()), 22, new(8, 2),
            () => true, action => { replacementCommits++; action(); });
        pending.SetResult(new([new() { Id = 3, TaskId = 77 }], null, "v1", 1));
        await read;
        Assert.Empty(model.CurrentTaskNoteVersions);
        Assert.Empty(model.NotePages.Items);
        Assert.Equal(0, replacementCommits);
    }

    [Fact]
    public async Task NoteHistoryCommitRechecksAccount()
    {
        var current = true;
        var reader = CreateProxy<INoteTestReader>(_ => Task.FromResult(new PageDto<TaskNoteVersionDto>([new() { Id = 2 }], null, "v1", 1)));
        var model = SummaryModel();
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => current, _ =>
        {
            current = false;
            throw new OperationCanceledException();
        });
        model.CurrentTask = new PresentationTask(new TaskDto { Id = 77 });
        model.IsPaneOpen = true;
        await model.RefreshNotePagesCommand.ExecuteAsync(null);
        Assert.Empty(model.CurrentTaskNoteVersions);
        Assert.Empty(model.NotePages.Items);
    }
}
