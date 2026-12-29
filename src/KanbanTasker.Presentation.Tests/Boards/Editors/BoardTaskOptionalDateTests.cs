using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PagedEditorDoesNotInventOptionalDatesOnOpenCancelOrUnchangedSave(bool hasDueDate)
    {
        DateTimeOffset? due = hasDueDate ? new(2026, 9, 29, 21, 0, 0, TimeSpan.Zero) : null;
        TaskDto? sent = null;
        var model = PagedBoardModel(method =>
        {
            Assert.Equal(nameof(IClientBoardTaskSession.SaveOwnedTaskAsync), method.Name);
            sent = Assert.IsType<TaskDto>(TestProxy.CurrentArguments![1]);
            return Task.FromResult(sent);
        }, metadata: new() { Id = 77, BoardId = 7, Category = "Open", DueAt = due });
        await model.InitializeAsync();
        await model.EditTaskAsync(77);
        AssertOptionalDates(model.CurrentTask.ToTaskDTO(), due);
        model.CancelEdit();
        AssertOptionalDates(Assert.Single(model.Board.Tasks).ToTaskDTO(), due);
        await model.EditTaskAsync(77);
        await model.SaveTaskAsync();
        Assert.NotNull(sent);
        AssertOptionalDates(sent, due);
        Assert.False(model.IsPaneOpen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalEditorDoesNotInventOptionalDatesOnOpenCancelOrUnchangedSave(bool hasDueDate)
    {
        DateTimeOffset? due = hasDueDate ? new(2026, 9, 29, 21, 0, 0, TimeSpan.Zero) : null;
        TaskDto? sent = null;
        var tasks = CreateProxy<ITaskServices>(method =>
        {
            if (method.Name != nameof(ITaskServices.SaveTask)) return method.Name switch
            {
                nameof(ITaskServices.GetSteps) => new List<TaskStepDto>(),
                nameof(ITaskServices.GetActivity) => new List<TaskActivityEntryDto>(),
                nameof(ITaskServices.GetAttachments) => new List<TaskAttachmentDto>(),
                nameof(ITaskServices.GetNoteVersions) => new List<TaskNoteVersionDto>(),
                nameof(ITaskServices.GetTags) => new List<string>(),
                _ => DefaultValue(method.ReturnType)
            };
            sent = Assert.IsType<TaskDto>(TestProxy.CurrentArguments![0]);
            return new RowOpResult<TaskDto>(sent) { Success = true };
        });
        var board = new PresentationBoard(new BoardDto
        {
            Id = 7,
            Tasks = [new() { Id = 77, BoardId = 7, Category = "Open", DueAt = due }]
        });
        var tags = CreateProxy<ITagServices>(method => method.Name == nameof(ITagServices.GetTags)
            ? new List<TaskTagDto>() : DefaultValue(method.ReturnType));
        var model = new BoardViewModel(board, CreateProxy<IBoardServices>(), CreateProxy<IBoardReadService>(), tasks, tags);
        await model.EditTaskAsync(77);
        AssertOptionalDates(model.CurrentTask.ToTaskDTO(), due);
        model.CancelEdit();
        AssertOptionalDates(Assert.Single(model.Board.Tasks).ToTaskDTO(), due);
        await model.EditTaskAsync(77);
        await model.SaveTaskAsync();
        Assert.NotNull(sent);
        AssertOptionalDates(sent, due);
        Assert.False(model.IsPaneOpen);
    }

    private static void AssertOptionalDates(TaskDto task, DateTimeOffset? due)
    {
        Assert.Equal(due, task.DueAt);
        Assert.Null(task.StartAt);
        Assert.Null(task.EndAt);
    }
}
