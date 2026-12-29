using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    private void CommitActivityMutation(Action<Action>? commit, Func<bool> isCurrent, Action publish)
    {
        if (!isCurrent()) return;
        void Apply()
        {
            if (!isCurrent()) throw new OperationCanceledException("The activity owner changed.");
            IsActivityBusy = false;
            publish();
        }
        try
        {
            if (commit is null) Apply();
            else commit(Apply);
        }
        catch (OperationCanceledException) { }
    }

    private IClientTaskActivityMutationSession RequireActivityMutationSession()
    {
        if (!UsesActivityPaging || _cloudPageReader is not IClientTaskActivityMutationSession session || _pageAccount is null)
            throw new OperationCanceledException("Reopen the board before changing activity.");
        _commitPageOwner!(() => { });
        return session;
    }

    private async Task<RowOpResult<TaskActivityEntryDto>> SaveActivityCoreAsync(TaskActivityEntryDto draft)
    {
        if (_cloudPageReader is not null || _dataModeService?.IsCloudMode == true)
        {
            var session = RequireActivityMutationSession();
            var saved = await session.SaveOwnedActivityAsync(_pageWorkspaceId, draft, CancellationToken.None, _pageAccount!);
            return new(saved) { Success = true };
        }

        var localTasks = LocalTaskScope.Capture(_taskServices, Board.WorkspaceId);
        return await Task.Run(() => draft.Id == 0 ? localTasks.AddActivity(draft) : localTasks.UpdateActivity(draft));
    }

    private async Task<RowOpResult> DeleteActivityCoreAsync(TaskActivityEntryDto entry)
    {
        if (_cloudPageReader is not null || _dataModeService?.IsCloudMode == true)
        {
            var session = RequireActivityMutationSession();
            await session.DeleteOwnedActivityAsync(_pageWorkspaceId, entry.TaskId, entry.Id, CancellationToken.None, _pageAccount!);
            return new() { Success = true };
        }

        var localTasks = LocalTaskScope.Capture(_taskServices, Board.WorkspaceId);
        return await Task.Run(() => localTasks.DeleteActivity(entry));
    }
}
