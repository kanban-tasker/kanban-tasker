using System.Reflection;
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
    [Fact]
    public async Task QueuedLocalCardStepCannotWriteAfterModeChangesDuringRead()
    {
        var cloud = false;
        var writes = 0;
        var local = CreateProxy<ITaskServices>(method =>
        {
            if (method.Name == nameof(ITaskServices.GetSteps))
            {
                cloud = true;
                return new List<TaskStepDto> { new() { Id = 3, TaskId = 77, Title = "Original" } };
            }
            writes++;
            throw new InvalidOperationException("No old-owner write expected.");
        });
        var tasks = CreateProxy<IAttachmentLocalServices>(method => method.Name == nameof(IClientLocalTaskScopeFactory.CaptureLocalWorkspace)
            ? local : throw new InvalidOperationException("Ambient dispatch is forbidden."));
        var mode = CreateProxy<IWorkspaceDataModeService>(method => method.Name == "get_IsCloudMode" ? cloud : DefaultValue(method.ReturnType));
        var model = new BoardViewModel(SummaryBoard(), CreateProxy<IBoardServices>(), CreateProxy<IBoardReadService>(), tasks, CreateProxy<ITagServices>(), dataModeService: mode);
        await model.SetStepCompleteFromBoardAsync(new() { StepCount = 1 }, new() { TaskId = 77, Id = 3 }, true);
        Assert.Equal(0, writes);
        Assert.Empty(model.LoadErrorMessage);
    }

    [Fact]
    public async Task LegacyCloudCardStepUsesPinnedReaderAndWriter()
    {
        var account = new ClientBillingAccountContext(7, 1);
        var calls = 0;
        var reader = CreateProxy<IAttachmentMutationReader>(method =>
        {
            calls++;
            Assert.Equal(account, TestProxy.CurrentArguments![3]);
            if (method.Name == nameof(IClientBoardTaskSession.ReadOwnedStepsAsync))
                return Task.FromResult<IReadOnlyList<TaskStepDto>>([new() { Id = 3, TaskId = 77 }]);
            Assert.Equal(nameof(IClientBoardTaskSession.SetOwnedStepCompletionAsync), method.Name);
            var step = Assert.IsType<TaskStepDto>(TestProxy.CurrentArguments![1]);
            Assert.True(step.IsComplete);
            return Task.FromResult(step);
        });
        var model = SummaryModel();
        model.ConfigureCloudPaging(reader, 11, account, () => true, action => action());
        var card = new KanbanTaskCard { StepCount = 1 };
        var preview = new KanbanStepPreview { TaskId = 77, Id = 3 };
        await model.SetStepCompleteFromBoardAsync(card, preview, true);
        Assert.Equal(2, calls);
        Assert.True(preview.IsComplete);
        Assert.Equal(1, card.CompletedStepCount);
    }

    [Fact]
    public async Task LocalEditorMetadataCannotPublishAfterModeSwitchDuringQueuedRead()
    {
        var cloud = false;
        var local = CreateProxy<ITaskServices>(method => method.Name switch
        {
            nameof(ITaskServices.GetSteps) => SwitchMode(),
            nameof(ITaskServices.GetActivity) => new List<TaskActivityEntryDto>(),
            nameof(ITaskServices.GetAttachments) => new List<TaskAttachmentDto>(),
            nameof(ITaskServices.GetNoteVersions) => new List<TaskNoteVersionDto>(),
            _ => throw new InvalidOperationException()
        });
        List<TaskStepDto> SwitchMode() { cloud = true; return [new() { Id = 3, TaskId = 77, Title = "Old data" }]; }
        var tasks = CreateProxy<IAttachmentLocalServices>(method => method.Name == nameof(IClientLocalTaskScopeFactory.CaptureLocalWorkspace)
            ? local : throw new InvalidOperationException("Ambient dispatch is forbidden."));
        var mode = CreateProxy<IWorkspaceDataModeService>(method => method.Name == "get_IsCloudMode" ? cloud : DefaultValue(method.ReturnType));
        var model = new BoardViewModel(SummaryBoard(), CreateProxy<IBoardServices>(), CreateProxy<IBoardReadService>(), tasks, CreateProxy<ITagServices>(), dataModeService: mode);
        model.CurrentTask = new(new TaskDto { Id = 77, BoardId = 7 });
        model.IsPaneOpen = true;
        await (Task)typeof(BoardViewModel).GetMethod("LoadTaskDetailsCollectionsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, null)!;
        Assert.Empty(model.CurrentTaskSteps);
    }
}
