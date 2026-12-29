using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    private sealed record CopyOwner(int WorkspaceId, Func<bool> IsCurrent,
        IClientBoardDestinationSession? Cloud, ClientBillingAccountContext? Account, IListServices? Local)
    {
        public void Verify()
        {
            if (!IsCurrent()) throw new OperationCanceledException("The copy owner changed.");
        }
    }

    private CopyOwner CaptureCopyOwner()
    {
        var board = Board;
        var workspace = board.WorkspaceId ?? 0;
        var mode = _dataModeService?.IsCloudMode == true;
        var reader = _cloudPageReader;
        var commit = _commitPageOwner;
        var owner = _isPageOwnerCurrent;
        var cloud = reader is not null || mode;
        bool Current() => ReferenceEquals(board, Board) && (Board.WorkspaceId ?? 0) == workspace &&
            mode == (_dataModeService?.IsCloudMode == true) && ReferenceEquals(reader, _cloudPageReader) &&
            (!cloud || ReferenceEquals(commit, _commitPageOwner) && owner?.Invoke() == true);
        if (cloud)
        {
            if (reader is not IClientBoardDestinationSession remote || _pageAccount is null || _pageWorkspaceId != workspace)
                throw new OperationCanceledException("Reopen the board before copying a task.");
            commit!(() => { });
            return new(workspace, Current, remote, _pageAccount, null);
        }
        var local = _listServices is IClientLocalListScopeFactory factory
            ? factory.CaptureLocalWorkspace(workspace) : _listServices;
        return new(workspace, Current, null, null, local);
    }

    public async Task<IReadOnlyList<TaskListDto>> GetTaskCopyTargetListsAsync()
    {
        var owner = CaptureCopyOwner();
        var result = owner.Cloud is not null
            ? await owner.Cloud.ReadLegacyCopyListsAsync(owner.WorkspaceId, owner.Account!, CancellationToken.None)
            : await Task.Run<IReadOnlyList<TaskListDto>>(() =>
            {
                owner.Verify();
                return owner.Local?.GetLists(includeItems: false) ?? [];
            });
        owner.Verify();
        return result;
    }

    public async Task CopyTaskToListAsync(int taskId, int listId)
    {
        if (_copyInProgress || _copyResultUnknown || taskId <= 0 || listId <= 0) return;
        var owner = CaptureCopyOwner();
        try
        {
            _copyInProgress = true;
            owner.Verify();
            if (owner.Cloud is not null)
                await owner.Cloud.CopyTaskToListAsync(owner.WorkspaceId, taskId, listId, owner.Account!, CancellationToken.None);
            else
            {
                if (owner.Local is null) return;
                var result = await Task.Run(() =>
                {
                    owner.Verify();
                    return owner.Local.ConvertTaskToItem(listId, taskId);
                });
                owner.Verify();
                if (!result.Success)
                {
                    TaskNavigationStatusMessage = "The task was not copied. " + result.ErrorMessage;
                    return;
                }
                if (result.Entity is null || result.Entity.Id <= 0 || result.Entity.ListId != listId)
                    throw new InvalidOperationException("The copied item was not confirmed.");
            }
            owner.Verify();
            TaskNavigationStatusMessage = "Task copied to list.";
        }
        catch (KanbanApiException ex) when (ex.StatusCode is { } status && (int)status is >= 400 and < 500 && status != HttpStatusCode.RequestTimeout)
        {
            if (owner.IsCurrent()) TaskNavigationStatusMessage = "The task was not copied. " + ex.Message;
        }
        catch (Exception)
        {
            if (!owner.IsCurrent()) return;
            _copyResultUnknown = true;
            OnPropertyChanged(nameof(CopyResultUnknown));
            TaskNavigationStatusMessage = "The copy may have completed. Check the destination list before copying again.";
        }
        finally { _copyInProgress = false; }
    }
}
