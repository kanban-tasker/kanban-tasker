using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    private sealed record FallbackTaskOwner(int WorkspaceId, int BoardId, Func<bool> IsCurrent,
        ITaskServices? Local, IClientBoardTaskSession? Cloud, ClientBillingAccountContext? Account)
    {
        public void Verify()
        {
            if (!IsCurrent()) throw new OperationCanceledException("The task owner changed.");
        }
    }

    private FallbackTaskOwner CaptureFallbackTaskOwner(bool editor = false)
    {
        var board = Board;
        var task = CurrentTask;
        var generation = _taskEditGeneration;
        var cloud = _cloudPageReader is not null || _dataModeService?.IsCloudMode == true;
        var commit = _commitPageOwner;
        var owner = _isPageOwnerCurrent;
        var workspace = board.WorkspaceId ?? 0;
        bool Current() => ReferenceEquals(board, Board) &&
            cloud == (_cloudPageReader is not null || _dataModeService?.IsCloudMode == true) &&
            (!cloud || ReferenceEquals(commit, _commitPageOwner) && owner?.Invoke() == true) &&
            (!editor || IsPaneOpen && ReferenceEquals(task, CurrentTask) && generation == _taskEditGeneration);
        if (cloud)
        {
            if (_cloudPageReader is not IClientBoardTaskSession remote || _pageAccount is null || _pageWorkspaceId != workspace)
                throw new OperationCanceledException("Reopen this board before loading task details.");
            commit!(() => { });
            return new(workspace, board.ID, Current, null, remote, _pageAccount);
        }
        return new(workspace, board.ID, Current, LocalTaskScope.Capture(_taskServices, board.WorkspaceId), null, null);
    }

    private async Task<TaskDetailsSnapshot> ReadFallbackEditorChildrenAsync(int taskId, FallbackTaskOwner owner)
    {
        owner.Verify();
        if (owner.Cloud is not null)
        {
            var steps = await owner.Cloud.ReadOwnedStepsAsync(owner.WorkspaceId, taskId, default, owner.Account!);
            owner.Verify();
            var attachments = await owner.Cloud.ReadOwnedAttachmentsAsync(owner.WorkspaceId, taskId, default, owner.Account!);
            owner.Verify();
            return new(steps.OrderBy(step => step.Position).ToList(), [], OrderAttachmentsForDisplay(attachments).ToList(), []);
        }
        return await Task.Run(() =>
        {
            owner.Verify();
            return new TaskDetailsSnapshot(owner.Local!.GetSteps(taskId).OrderBy(step => step.Position).ToList(),
                owner.Local.GetActivity(taskId).ToList(), OrderAttachmentsForDisplay(owner.Local.GetAttachments(taskId)).ToList(),
                owner.Local.GetNoteVersions(taskId).ToList());
        });
    }

    private async Task<bool> SaveFallbackBoardStepAsync(int taskId, int stepId, bool complete, FallbackTaskOwner owner)
    {
        owner.Verify();
        if (owner.Cloud is not null)
        {
            var steps = await owner.Cloud.ReadOwnedStepsAsync(owner.WorkspaceId, taskId, default, owner.Account!);
            owner.Verify();
            var step = steps.SingleOrDefault(item => item.Id == stepId);
            if (step is null) return false;
            step.IsComplete = complete;
            step.CompletedAt = complete ? DateTimeOffset.Now : null;
            await owner.Cloud.SetOwnedStepCompletionAsync(owner.WorkspaceId, step, default, owner.Account!);
            owner.Verify();
            return true;
        }
        return await Task.Run(() =>
        {
            owner.Verify();
            var step = owner.Local!.GetSteps(taskId).SingleOrDefault(item => item.Id == stepId);
            if (step is null) return false;
            owner.Verify();
            step.IsComplete = complete;
            step.CompletedAt = complete ? DateTimeOffset.Now : null;
            return owner.Local.SetStepCompletion(taskId, stepId, complete).Success;
        });
    }

    private async Task<IReadOnlyList<TaskDto>> ReadFallbackBoardTasksAsync(FallbackTaskOwner owner, bool includeArchived)
    {
        owner.Verify();
        var tasks = owner.Cloud is not null
            ? await owner.Cloud.ReadLegacyBoardTasksAsync(owner.WorkspaceId, owner.BoardId, includeArchived, default, owner.Account!)
            : await Task.Run<IReadOnlyList<TaskDto>>(() =>
            {
                owner.Verify();
                return owner.Local!.SearchTasks(new TaskSearchOptions { BoardId = owner.BoardId, IncludeArchived = includeArchived });
            });
        owner.Verify();
        return tasks;
    }
}
