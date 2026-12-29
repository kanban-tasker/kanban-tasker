using System.Runtime.CompilerServices;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    private static void SetUncertainAttachmentUpload(AttachmentUploadItemViewModel upload)
    {
        upload.Status = "unknown";
        upload.ErrorMessage = "Save was not confirmed. Refresh attachments to check the result before adding this file again.";
    }

    private readonly ConditionalWeakTable<AttachmentUploadItemViewModel, AttachmentOperationContext> _attachmentOwners = new();
    private readonly ConditionalWeakTable<TaskAttachmentDto, AttachmentOperationContext> _pendingAttachmentOwners = new();

    private sealed class LocalAttachmentOutcome
    {
        public bool IsUncertain { get; set; }
    }

    private sealed record AttachmentOperationContext(
        int TaskId,
        int WorkspaceId,
        string TaskFolder,
        ITaskServices? LocalTasks,
        IClientBoardTaskSession? CloudSession,
        ClientBillingAccountContext? Account,
        Func<bool> IsCurrent,
        Action<Action>? Commit)
    {
        public LocalAttachmentOutcome LocalOutcome { get; } = new();

        public void Verify()
        {
            if (!IsCurrent()) throw new OperationCanceledException("The attachment owner changed.");
        }

        public void Publish(Action action)
        {
            Verify();
            void Apply() { Verify(); action(); }
            if (Commit is null) Apply();
            else Commit(Apply);
        }
    }

    private AttachmentOperationContext CaptureAttachmentOwner()
    {
        var task = CurrentTask;
        var board = Board;
        var generation = _taskEditGeneration;
        var taskId = task.ID;
        var workspaceId = board.WorkspaceId ?? 0;
        var cloudMode = _dataModeService?.IsCloudMode == true;
        var reader = _cloudPageReader;
        var commit = _commitPageOwner;
        var owner = _isPageOwnerCurrent;
        var cloud = reader is not null || cloudMode;
        bool IsCurrent() => ReferenceEquals(task, CurrentTask) && task.ID == taskId &&
            ReferenceEquals(board, Board) && (board.WorkspaceId ?? 0) == workspaceId && generation == _taskEditGeneration &&
            cloudMode == (_dataModeService?.IsCloudMode == true) && ReferenceEquals(reader, _cloudPageReader) &&
            (!cloud || ReferenceEquals(commit, _commitPageOwner) && owner?.Invoke() == true);

        IClientBoardTaskSession? session = null;
        if (cloud)
        {
            session = reader as IClientBoardTaskSession;
            if (session is null || _pageAccount is null || _pageWorkspaceId != workspaceId)
                throw new OperationCanceledException("Reopen the board before attaching a file.");
            commit!(() => { });
        }

        return new(taskId, workspaceId, GetTaskFolder(task),
            cloud ? null : LocalTaskScope.Capture(_taskServices, workspaceId),
            session, cloud ? _pageAccount : null, IsCurrent, cloud ? commit : null);
    }
}
