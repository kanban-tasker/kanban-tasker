using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    private sealed record InitialBoardReadOwner(int WorkspaceId, int BoardId, Func<bool> IsCurrent,
        Action<Action> Commit, IBoardReadService? Local, IClientBoardTaskSession? Cloud,
        ClientBillingAccountContext? Account)
    {
        public void Verify()
        {
            if (!IsCurrent()) throw new OperationCanceledException("The board owner changed.");
        }
    }

    private InitialBoardReadOwner CaptureInitialBoardReadOwner()
    {
        var id = Board.ID;
        var workspace = Board.WorkspaceId;
        var mode = _dataModeService?.IsCloudMode;
        var cloud = _cloudPageReader is not null || _dataModeService?.IsCloudMode == true;
        var reader = _cloudPageReader;
        var account = _pageAccount;
        var commit = _commitPageOwner;
        var owner = _isPageOwnerCurrent;
        bool Current() => Board.ID == id && Board.WorkspaceId == workspace &&
            mode == _dataModeService?.IsCloudMode &&
            cloud == (_cloudPageReader is not null || _dataModeService?.IsCloudMode == true) &&
            (!cloud || ReferenceEquals(reader, _cloudPageReader) && ReferenceEquals(commit, _commitPageOwner) &&
                account == _pageAccount && _pageWorkspaceId == workspace && owner?.Invoke() == true);
        void Commit(Action action)
        {
            if (!Current()) throw new OperationCanceledException("The board owner changed.");
            if (cloud) commit!(() => { if (!Current()) throw new OperationCanceledException(); action(); });
            else action();
        }
        if (cloud)
        {
            if (reader is null || account is null || commit is null || !Current())
                throw new OperationCanceledException("Reopen the board before loading its contents.");
            return new(workspace!.Value, id, Current, Commit, null, reader as IClientBoardTaskSession, account);
        }
        var local = _boardReadService is IClientLocalBoardReadScopeFactory factory
            ? factory.CaptureLocalWorkspace(workspace ?? throw new OperationCanceledException("Select a local workspace."))
            : _boardReadService;
        return new(workspace ?? 0, id, Current, Commit, local, null, null);
    }

    private static async Task<(BoardEditorConfiguration Configuration, IReadOnlyList<TaskDto> Tasks)>
        ReadInitialBoardAsync(InitialBoardReadOwner owner, bool archived, CancellationToken cancellationToken)
    {
        owner.Verify();
        if (owner.Account is not null && owner.Cloud is null)
            throw new InvalidOperationException("The owner-bound legacy board reader is unavailable.");
        if (owner.Cloud is not null)
        {
            var configuration = await owner.Cloud.ReadLegacyBoardConfigurationAsync(owner.WorkspaceId, owner.BoardId,
                cancellationToken, owner.Account!);
            owner.Verify();
            var tasks = await owner.Cloud.ReadLegacyBoardTasksAsync(owner.WorkspaceId, owner.BoardId, archived,
                cancellationToken, owner.Account!);
            owner.Verify();
            return (configuration, tasks);
        }
        var columns = owner.Local!.GetColumnsAsync(owner.BoardId, cancellationToken);
        var tags = owner.Local.GetTagsAsync(cancellationToken);
        var localTasks = owner.Local.SearchTasksAsync(new TaskSearchOptions { BoardId = owner.BoardId, IncludeArchived = archived }, cancellationToken);
        await Task.WhenAll(columns, tags, localTasks);
        owner.Verify();
        return (new(await columns, await tags), await localTasks);
    }
}
