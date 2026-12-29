using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Api.Client;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed partial class RemoteBoardReadService : IClientColumnMutationSession, IClientTaskChildSession, IClientBoardAnchorPageReader,
    IClientEffectiveBoardPageReader
{
    public async Task<PageDto<BoardColumnSummaryDto>> ReadEffectiveBoardColumnsPageAsync(int workspaceId, int boardId,
        TaskSearchOptions query, PageRequest page, int? anchorColumnId, int? beforeColumnId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var capability = await ReadPageCapabilitiesAsync(workspaceId, account, token, cancellationToken);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (capability is not { Version: 1 } || !capability.Collections.Contains("effective-board-columns")
            || !capability.Collections.Contains("task-effective-columns") || !capability.Collections.Contains("task-effective-column-move")
            || !capability.Collections.Contains("effective-column-first-id") || !capability.Collections.Contains("effective-column-before-anchors"))
            throw new InvalidOperationException("This backend does not support configured board windows.");
        var result = await apiClient.GetEffectiveBoardColumnsPageAsync(workspaceId, boardId, query, page,
            cancellationToken, token, anchorColumnId, beforeColumnId);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (result.IsAnchoredWindow != (anchorColumnId.HasValue || beforeColumnId.HasValue))
        {
            throw new InvalidOperationException("The configured header window did not match the request.");
        }

        return result;
    }
    public async Task<PageDto<BoardColumnSummaryDto>> ReadAnchoredBoardColumnsPageAsync(int workspaceId, int boardId,
        TaskSearchOptions query, PageRequest page, BoardColumnPageAnchor anchor,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var result = await apiClient.GetBoardColumnsPageAsync(workspaceId, boardId, query, page, cancellationToken, token, anchor);
        VerifyPageOwner(workspaceId, account, cancellationToken);

        if (!result.IsAnchoredWindow)
        {
            throw new InvalidOperationException("The backend did not preserve the requested column window.");
        }

        return result;
    }

    public async Task<PageDto<TaskStepDto>> ReadStepsPageAsync(int workspaceId, int taskId, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account, int? anchorStepId = null, int? beforeStepId = null)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);

        if (anchorStepId is not null || beforeStepId is not null)
        {
            var capability = await ReadPageCapabilitiesAsync(workspaceId, account, token, cancellationToken);
            VerifyPageOwner(workspaceId, account, cancellationToken);
            RequireChildAnchorCapability(capability, beforeStepId is not null ? "task-step-before-anchors" : "task-step-anchors");
        }
        var result = await apiClient.GetTaskStepsPageAsync(workspaceId, taskId, page, cancellationToken, token, anchorStepId, beforeStepId);
        VerifyPageOwner(workspaceId, account, cancellationToken);

        if (result.Items.Any(step => step.TaskId != taskId))
        {
            throw new InvalidOperationException("The checklist page does not match this task.");
        }

        RequireChildAnchorWindow(result, anchorStepId ?? beforeStepId);
        return result;
    }

    public async Task<PageDto<TaskAttachmentDto>> ReadAttachmentsPageAsync(int workspaceId, int taskId, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account, int? anchorAttachmentId = null, int? beforeAttachmentId = null)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);

        if (anchorAttachmentId is not null || beforeAttachmentId is not null)
        {
            var capability = await ReadPageCapabilitiesAsync(workspaceId, account, token, cancellationToken);
            VerifyPageOwner(workspaceId, account, cancellationToken);
            RequireChildAnchorCapability(capability, beforeAttachmentId is not null ? "task-attachment-before-anchors" : "task-attachment-anchors");
        }
        var result = await apiClient.GetTaskAttachmentsPageAsync(workspaceId, taskId, page, cancellationToken, token, anchorAttachmentId, beforeAttachmentId);
        VerifyPageOwner(workspaceId, account, cancellationToken);

        if (result.Items.Any(attachment => attachment.TaskId != taskId))
        {
            throw new InvalidOperationException("The attachment page does not match this task.");
        }

        RequireChildAnchorWindow(result, anchorAttachmentId ?? beforeAttachmentId);
        return result;
    }

    private static void RequireChildAnchorCapability(PagingCapabilitiesDto? capability, string name)
    {
        if (capability is not { Version: 1 } || !capability.Collections.Contains(name))
        {
            throw new InvalidOperationException("The backend cannot preserve this task-detail window. Return to the start of results.");
        }

    }

    private static void RequireChildAnchorWindow<T>(PageDto<T> page, int? anchor)
    {
        if (anchor is not null && !page.IsAnchoredWindow)
        {
            throw new InvalidOperationException("The backend did not preserve this task-detail window.");
        }

    }

    public async Task<TaskStepDto> ReadOwnedStepAsync(int workspaceId, int taskId, int stepId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var result = await apiClient.GetStepAsync(workspaceId, taskId, stepId, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);

        if (result.TaskId != taskId || result.Id != stepId)
        {
            throw new InvalidOperationException("The checklist entry does not match this task.");
        }

        return result;
    }

    public async Task<TaskStepAppendResultDto> AppendOwnedStepAsync(int workspaceId, int taskId, TaskStepAppendRequestDto request,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var result = await apiClient.AppendStepAsync(workspaceId, taskId, request, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (result.Step.TaskId != taskId || result.Step.Id <= 0 || string.IsNullOrWhiteSpace(result.CollectionVersion))
        {
            throw new InvalidOperationException("The appended checklist entry does not match this task.");
        }

        return result;
    }

    public async Task<ColumnMutationResultDto> WriteOwnedColumnAsync(int workspaceId, int boardId, ColumnWriteRequestDto request,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var result = await apiClient.WriteColumnAsync(workspaceId, boardId, request, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (string.IsNullOrWhiteSpace(result.CollectionVersion) || result.Column is null || result.Column.BoardId != boardId
            || result.Column.Id <= 0 || request.Column.Id > 0 && result.Column.Id != request.Column.Id)
            throw new InvalidOperationException("The saved column does not match this board.");
        return result;
    }

    public async Task<ColumnMutationResultDto> ReorderOwnedColumnsAsync(int workspaceId, int boardId, ColumnOrderRequestDto request,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var result = await apiClient.ReorderColumnsIncrementalAsync(workspaceId, boardId, request, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (string.IsNullOrWhiteSpace(result.CollectionVersion) || result.Column is not null)
        {
            throw new InvalidOperationException("The column order response is invalid.");
        }

        return result;
    }

    public async Task<ColumnMutationResultDto> RemoveOwnedColumnAsync(int workspaceId, int boardId, int columnId, ColumnDeleteRequestDto request,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var result = await apiClient.RemoveColumnAsync(workspaceId, boardId, columnId, request, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (string.IsNullOrWhiteSpace(result.CollectionVersion) || result.Column is not null)
        {
            throw new InvalidOperationException("The column removal response is invalid.");
        }

        return result;
    }

    public async Task DeleteOwnedAttachmentAsync(int workspaceId, int taskId, int attachmentId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        await apiClient.DeleteAttachmentAsync(workspaceId, taskId, attachmentId, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
    }

    public async Task DownloadOwnedAttachmentAsync(int workspaceId, int taskId, int attachmentId, System.IO.Stream destination,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        await apiClient.DownloadAttachmentAsync(workspaceId, taskId, attachmentId, destination, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
    }

    public async Task<TaskAttachmentDto> UploadOwnedAttachmentAsync(int workspaceId, BoardTaskAttachmentUpload upload,
        Action<AttachmentTransferProgress> progress, CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var result = await apiClient.UploadAttachmentAsync(workspaceId, upload.TaskId, upload.Content,
            upload.FileName, upload.ContentType, upload.ClientUploadId, progress, cancellationToken, accountAccessToken: token);
        VerifyPageOwner(workspaceId, account, cancellationToken);

        if (result.TaskId != upload.TaskId)
        {
            throw new InvalidOperationException("The uploaded attachment does not match this task.");
        }

        return result;
    }

    public async Task<BoardEditorConfiguration> ReadLegacyBoardConfigurationAsync(int workspaceId, int boardId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        _ = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        throw new InvalidOperationException("Cloud board metadata requires the paged collection contract.");
    }

    public async Task<System.Collections.Generic.IReadOnlyList<TaskDto>> ReadLegacyBoardTasksAsync(int workspaceId, int boardId, bool includeArchived,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        _ = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        throw new InvalidOperationException("Cloud board tasks require the paged collection contract.");
    }

    public async Task<System.Collections.Generic.IReadOnlyList<TaskStepDto>> ReadOwnedStepsAsync(int workspaceId, int taskId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var result = await apiClient.GetStepsAsync(workspaceId, taskId, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);

        if (result.Any(step => step.TaskId != taskId))
        {
            throw new InvalidOperationException("The checklist does not match this task.");
        }

        return result;
    }

    public async Task<System.Collections.Generic.IReadOnlyList<TaskAttachmentDto>> ReadOwnedAttachmentsAsync(int workspaceId, int taskId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var result = await apiClient.GetAttachmentsAsync(workspaceId, taskId, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);

        if (result.Any(attachment => attachment.TaskId != taskId))
        {
            throw new InvalidOperationException("The attachments do not match this task.");
        }

        return result;
    }

    public async Task<TaskStepDto> SaveOwnedStepAsync(int workspaceId, TaskStepDto step,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        if (step.Id > 0) throw new InvalidOperationException("Existing steps require a field-specific update.");
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var result = await apiClient.SaveStepAsync(workspaceId, step, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (result.TaskId != step.TaskId || step.Id > 0 && result.Id != step.Id)
        {
            throw new InvalidOperationException("The saved checklist entry does not match the request.");
        }

        return result;
    }

    public async Task<TaskStepDto> SetOwnedStepCompletionAsync(int workspaceId, TaskStepDto step,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var result = await apiClient.SetStepCompletionAsync(workspaceId, step.TaskId, step.Id, step.IsComplete, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        return result;
    }

    public async Task<bool> SupportsBoardTaskPagesAsync(int workspaceId, CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var capability = await ReadPageCapabilitiesAsync(workspaceId, account, token, cancellationToken);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        string[] required = ["tasks", "task-metadata", "board-columns", "board-column-anchor", "task-group-move", "atomic-column-rename", "column-mutations",
            "task-steps", "task-attachments", "step-append", "task-before-anchors"];
        if (capability is not { Version: 1 } || required.Any(value => !capability.Collections.Contains(value)))
        {
            throw new InvalidOperationException("The backend board paging contract is not compatible with this app.");
        }

        return true;
    }

    public async Task<BoardEditorConfiguration> ReadEditorConfigurationAsync(int workspaceId, int boardId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var capability = await ReadPageCapabilitiesAsync(workspaceId, account, token, cancellationToken);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (capability is not { Version: 1 } || !capability.Collections.Contains("tags"))
        {
            throw new InvalidOperationException("The backend does not support complete selected tag colors.");
        }

        return new([], []);
    }

    public async Task<TaskDto> SaveOwnedTaskAsync(int workspaceId, TaskDto task,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var result = await apiClient.SaveTaskAsync(workspaceId, task, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (result.BoardId != task.BoardId || result.Id <= 0 || task.Id > 0 && result.Id != task.Id)
        {
            throw new InvalidOperationException("The saved task does not match the request.");
        }

        return result;
    }

    public async Task<MoveTaskResultDto> MoveOwnedTaskAsync(int workspaceId, int boardId, int taskId,
        MoveTaskRequestDto request, CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var result = await apiClient.MoveTaskAsync(workspaceId, taskId, request, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (result.Task.Id != taskId || result.Task.BoardId != boardId)
        {
            throw new InvalidOperationException("The moved task does not match the request.");
        }

        return result;
    }

    public async Task DeleteOwnedTaskAsync(int workspaceId, int taskId, CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        await apiClient.DeleteTaskAsync(workspaceId, taskId, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
    }

    public async Task DeleteOwnedStepAsync(int workspaceId, int taskId, int stepId, CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        await apiClient.DeleteStepAsync(workspaceId, taskId, stepId, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
    }

    public async Task ArchiveOwnedTaskAsync(int workspaceId, int taskId, CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        await apiClient.ArchiveTaskAsync(workspaceId, taskId, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
    }

    public async Task<PageDto<BoardColumnSummaryDto>> ReadBoardColumnsPageAsync(int workspaceId, int boardId,
        TaskSearchOptions query, PageRequest page, CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var result = await apiClient.GetBoardColumnsPageAsync(workspaceId, boardId, query, page, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        return result;
    }

    public async Task<bool> SupportsTaskPagesAsync(int workspaceId, CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var capability = await ReadPageCapabilitiesAsync(workspaceId, account, token, cancellationToken);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (capability is not { Version: 1 } || !capability.Collections.Contains("tasks")
            || !capability.Collections.Contains("task-metadata") || !capability.Collections.Contains("atomic-column-rename"))
            throw new InvalidOperationException("The backend task paging contract is not compatible with this app.");

        return true;
    }

    public async Task<PageDto<TaskSummaryDto>> ReadTasksPageAsync(int workspaceId, TaskSearchOptions query, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);

        if (query.BeforeTaskId.HasValue)
        {
            var capabilities = await ReadPageCapabilitiesAsync(workspaceId, account, token, cancellationToken);
            VerifyPageOwner(workspaceId, account, cancellationToken);
            if (capabilities is not { Version: 1 } || !capabilities.Collections.Contains("task-before-anchors"))
            {
                throw new InvalidOperationException("The backend cannot read preceding task windows.");
            }

        }
        var result = await apiClient.GetTasksPageAsync(workspaceId, query, page, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (query.BeforeTaskId.HasValue && !result.IsAnchoredWindow)
        {
            throw new InvalidOperationException("The backend did not preserve the preceding task window.");
        }

        return result;
    }

    public async Task<TaskMetadataDto> ReadTaskMetadataAsync(int workspaceId, int taskId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var result = await apiClient.GetTaskMetadataAsync(workspaceId, taskId, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        return result;
    }
}
