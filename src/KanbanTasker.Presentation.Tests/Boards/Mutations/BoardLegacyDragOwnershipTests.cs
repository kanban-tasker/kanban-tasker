using System.Reflection;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Fact]
    public async Task LocalDragCannotDispatchToCloudAfterWaitingForAnotherMove()
    {
        var cloud = false;
        var captures = 0;
        var calls = 0;
        var local = CreateProxy<ITaskServices>(_ => { calls++; throw new InvalidOperationException(); });
        var tasks = CreateProxy<IAttachmentLocalServices>(method =>
        {
            Assert.Equal(nameof(IClientLocalTaskScopeFactory.CaptureLocalWorkspace), method.Name);
            captures++;
            return local;
        });
        var mode = CreateProxy<IWorkspaceDataModeService>(method => method.Name == "get_IsCloudMode" ? cloud : DefaultValue(method.ReturnType));
        var model = new BoardViewModel(SummaryBoard(), CreateProxy<IBoardServices>(), CreateProxy<IBoardReadService>(), tasks,
            CreateProxy<ITagServices>(), dataModeService: mode);
        var gate = (SemaphoreSlim)typeof(BoardViewModel).GetField("_cardMovePersistenceGate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(model)!;
        await gate.WaitAsync();
        var move = model.PersistCustomCardMoveAsync(new() { TaskId = 77, TargetColumn = "Done" });
        Assert.Equal(1, captures);
        cloud = true;
        gate.Release();
        Assert.False(await move);
        Assert.Equal(0, calls);
        Assert.Empty(model.LoadErrorMessage);
    }

    [Fact]
    public async Task LegacyCloudDragPinsOwnerAndRejectsLateResponseWithSameTaskId()
    {
        var current = true;
        var reply = new TaskCompletionSource<MoveTaskResultDto>();
        var reader = CreateProxy<IAttachmentMutationReader>(method =>
        {
            Assert.Equal(nameof(IClientBoardTaskSession.MoveOwnedTaskAsync), method.Name);
            var request = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
            Assert.Equal(88, request.BeforeTaskId);
            Assert.Equal(66, request.AfterTaskId);
            Assert.False(string.IsNullOrWhiteSpace(request.ClientMoveId));
            Assert.Equal(new ClientBillingAccountContext(7, 1), TestProxy.CurrentArguments![5]);
            return reply.Task;
        });
        var model = SummaryModel();
        model.Board.Tasks.Add(new(new TaskDto { Id = 77, BoardId = 7, Category = "Original" }));
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => current, action => action());
        var move = model.PersistCustomCardMoveAsync(new() { TaskId = 77, TargetColumn = "Done", BeforeTaskId = 88, AfterTaskId = 66 });
        current = false;
        model.Board = new(new BoardDto { Id = 7, WorkspaceId = 11, Tasks = [new() { Id = 77, BoardId = 7, Category = "Replacement" }] });
        reply.SetResult(new() { Task = new() { Id = 77, BoardId = 7, Category = "Done" } });
        Assert.False(await move);
        Assert.Equal("Replacement", Assert.Single(model.Board.Tasks).Category);
    }
}
