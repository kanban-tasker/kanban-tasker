using KanbanTasker.Presentation.Models;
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
    public async Task LocalEditorCancelRestoresCategoryDetailsAndOrderWithoutDraftWrites(bool renamePersistedColumn)
    {
        var writes = 0;
        var taskServices = CreateProxy<ITaskServices>(method => method.Name switch
        {
            nameof(ITaskServices.GetSteps) => new List<TaskStepDto>(),
            nameof(ITaskServices.GetActivity) => new List<TaskActivityEntryDto>(),
            nameof(ITaskServices.GetAttachments) => new List<TaskAttachmentDto>(),
            nameof(ITaskServices.GetNoteVersions) => new List<TaskNoteVersionDto>(),
            nameof(ITaskServices.GetTags) => new List<string>(),
            nameof(ITaskServices.UpdateColumnName) when renamePersistedColumn => RecordColumnRename(),
            _ => RejectLocalCancelWrite()
        });
        var board = new PresentationBoard(new BoardDto
        {
            Id = 7,
            Tasks =
            [
                new TaskDto { Id = 77, BoardId = 7, Title = "Saved title", Description = "Saved notes", Category = "Open", PositionKey = 10 },
                new TaskDto { Id = 78, BoardId = 7, Title = "Other task", Category = "Review", PositionKey = 20 }
            ]
        });
        var boardServices = CreateProxy<IBoardServices>(method => method.Name == nameof(IBoardServices.SaveColumn)
            ? new RowOpResult<ColumnDto>((ColumnDto)TestProxy.CurrentArguments![0]!) { Success = true }
            : DefaultValue(method.ReturnType));
        var model = new BoardViewModel(board, boardServices,
            CreateProxy<IBoardReadService>(), taskServices, CreateProxy<ITagServices>());

        await model.EditTaskAsync(77);
        if (renamePersistedColumn)
        {
            model.Columns.Add(new(new ColumnDto { Id = 1, BoardId = 7, ColumnName = "Open" }));
            model.ColumnNames.Add("Open");
            Assert.True(model.RenameColumn("Open", "Working"));
        }

        model.CurrentTask.Category = "Review";
        model.CurrentTask.Title = "Canceled title";
        model.CurrentTask.Description = "Canceled notes";
        model.CancelEdit();
        await model.EditTaskAsync(77);

        var savedCategory = renamePersistedColumn ? "Working" : "Open";
        Assert.Equal(savedCategory, model.CurrentTask.Category);
        Assert.Equal("Saved title", model.CurrentTask.Title);
        Assert.Equal("Saved notes", model.CurrentTask.Description);
        Assert.Equal([77, 78], model.Board.Tasks.Select(task => task.ID));
        Assert.Equal([10L, 20L], model.Board.Tasks.Select(task => task.PositionKey));
        Assert.Equal(1, model.Board.Tasks.Count(task => task.Category == savedCategory));
        Assert.Equal(1, model.Board.Tasks.Count(task => task.Category == "Review"));
        Assert.Equal(renamePersistedColumn ? 1 : 0, writes);

        object? RecordColumnRename()
        {
            writes++;
            return null;
        }

        object RejectLocalCancelWrite()
        {
            writes++;
            throw new InvalidOperationException("Cancel must not persist a task mutation.");
        }
    }
}
