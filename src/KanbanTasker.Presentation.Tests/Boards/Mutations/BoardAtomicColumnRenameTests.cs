using System.Reflection;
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
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void ColumnRenameUsesServerAtomicMutationWhenCapabilityWasVerified(bool supported, int expectedLegacyCalls)
    {
        var writes = 0;
        var boards = CreateProxy<IBoardServices>(method => method.Name == "SaveColumn"
            ? new RowOpResult<ColumnDto>((ColumnDto)TestProxy.CurrentArguments![0]!) { Success = true }
            : DefaultValue(method.ReturnType));
        var tasks = CreateProxy<ITaskServices>(method =>
        {
            if (method.Name == "UpdateColumnName") writes++;
            return DefaultValue(method.ReturnType);
        });
        var model = new BoardViewModel(new PresentationBoard(new BoardDto
        {
            Id = 7, Tasks = [new() { Id = 77, BoardId = 7, Category = "Open" }]
        }), boards, CreateProxy<IBoardReadService>(), tasks, CreateProxy<ITagServices>());
        model.Columns.Add(new(new ColumnDto { Id = 1, BoardId = 7, ColumnName = "Open" }));
        model.ColumnNames.Add("Open");
        typeof(BoardViewModel).GetField("_serverTaskPagingAvailable", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(model, supported);

        Assert.True(model.UpdateColumnDetails("Open", "Working", 0));
        Assert.Equal(expectedLegacyCalls, writes);
        Assert.Equal("Working", model.Board.Tasks.Single().Category);
    }
}
