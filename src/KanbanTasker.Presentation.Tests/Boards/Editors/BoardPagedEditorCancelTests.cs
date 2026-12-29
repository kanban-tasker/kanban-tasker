using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PagedEditorCancelReopensPersistedCategoryAndDetailsWithoutWriting(bool refreshBeforeReopen)
    {
        var writes = 0;
        var model = PagedBoardModel(mutation: method =>
        {
            writes++;
            throw new InvalidOperationException($"Cancel must not write: {method.Name}");
        }, metadata: new TaskMetadataDto
        {
            Id = 77, BoardId = 7, Title = "Saved title", Description = "Saved notes", Category = "Open"
        });
        await model.InitializeAsync();
        await model.EditTaskAsync(77);
        model.CurrentTask.Category = "QA Column 001";
        model.CurrentTask.Title = "Canceled title";
        model.CurrentTask.Description = "Canceled notes";
        var cached = Assert.Single(model.Board.Tasks);
        Assert.NotSame(cached, model.CurrentTask);
        Assert.Equal("Open", cached.Category);
        Assert.Equal("Saved title", cached.Title);
        Assert.Equal("Saved notes", cached.Description);
        model.CancelEdit();
        if (refreshBeforeReopen) await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        await model.EditTaskAsync(77);
        Assert.Equal("Open", model.CurrentTask.Category);
        Assert.Equal("Saved title", model.CurrentTask.Title);
        Assert.Equal("Saved notes", model.CurrentTask.Description);
        Assert.Equal("Open", Assert.Single(model.Board.Tasks).Category);
        Assert.Equal(0, writes);
    }
}
