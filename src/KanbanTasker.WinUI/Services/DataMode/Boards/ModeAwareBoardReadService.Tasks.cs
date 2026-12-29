using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Api.Client;
using System;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed partial class ModeAwareBoardReadService : IClientColumnMutationSession, IClientTaskChildSession, IClientBoardAnchorPageReader,
    IClientTaskActivityMutationSession, IClientEffectiveBoardPageReader
{
    public async Task<PageDto<BoardColumnSummaryDto>> ReadEffectiveBoardColumnsPageAsync(int workspaceId, int boardId,
        TaskSearchOptions query, PageRequest page, int? anchorColumnId, int? beforeColumnId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.ReadEffectiveBoardColumnsPageAsync(workspaceId, boardId, query, page,
            anchorColumnId, beforeColumnId, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task<System.Collections.Generic.IReadOnlyList<TaskDto>> ReadLegacyBoardTasksAsync(int workspaceId, int boardId, bool includeArchived,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.ReadLegacyBoardTasksAsync(workspaceId, boardId, includeArchived, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task<TaskActivityEntryDto> SaveOwnedActivityAsync(int workspaceId, TaskActivityEntryDto entry,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.SaveOwnedActivityAsync(workspaceId, entry, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task DeleteOwnedActivityAsync(int workspaceId, int taskId, int activityId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        await cloud.DeleteOwnedActivityAsync(workspaceId, taskId, activityId, cancellationToken, account);
        RequireCloud();
    }

    public async Task<PageDto<BoardColumnSummaryDto>> ReadAnchoredBoardColumnsPageAsync(int workspaceId, int boardId,
        TaskSearchOptions query, PageRequest page, BoardColumnPageAnchor anchor,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.ReadAnchoredBoardColumnsPageAsync(workspaceId, boardId, query, page, anchor, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task<PageDto<TaskStepDto>> ReadStepsPageAsync(int workspaceId, int taskId, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account, int? anchorStepId = null, int? beforeStepId = null)
    {
        RequireCloud();
        var result = await cloud.ReadStepsPageAsync(workspaceId, taskId, page, cancellationToken, account, anchorStepId, beforeStepId);
        RequireCloud();
        return result;
    }

    public async Task<PageDto<TaskAttachmentDto>> ReadAttachmentsPageAsync(int workspaceId, int taskId, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account, int? anchorAttachmentId = null, int? beforeAttachmentId = null)
    {
        RequireCloud();
        var result = await cloud.ReadAttachmentsPageAsync(workspaceId, taskId, page, cancellationToken, account, anchorAttachmentId, beforeAttachmentId);
        RequireCloud();
        return result;
    }

    public async Task<TaskStepDto> ReadOwnedStepAsync(int workspaceId, int taskId, int stepId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.ReadOwnedStepAsync(workspaceId, taskId, stepId, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task<TaskStepAppendResultDto> AppendOwnedStepAsync(int workspaceId, int taskId, TaskStepAppendRequestDto request,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.AppendOwnedStepAsync(workspaceId, taskId, request, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task<ColumnMutationResultDto> WriteOwnedColumnAsync(int workspaceId, int boardId, ColumnWriteRequestDto request,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.WriteOwnedColumnAsync(workspaceId, boardId, request, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task<ColumnMutationResultDto> ReorderOwnedColumnsAsync(int workspaceId, int boardId, ColumnOrderRequestDto request,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.ReorderOwnedColumnsAsync(workspaceId, boardId, request, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task<ColumnMutationResultDto> RemoveOwnedColumnAsync(int workspaceId, int boardId, int columnId, ColumnDeleteRequestDto request,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.RemoveOwnedColumnAsync(workspaceId, boardId, columnId, request, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task DeleteOwnedAttachmentAsync(int workspaceId, int taskId, int attachmentId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        await cloud.DeleteOwnedAttachmentAsync(workspaceId, taskId, attachmentId, cancellationToken, account);
        RequireCloud();
    }

    public async Task DownloadOwnedAttachmentAsync(int workspaceId, int taskId, int attachmentId, System.IO.Stream destination,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        await cloud.DownloadOwnedAttachmentAsync(workspaceId, taskId, attachmentId, destination, cancellationToken, account);
        RequireCloud();
    }

    public async Task<TaskAttachmentDto> UploadOwnedAttachmentAsync(int workspaceId, BoardTaskAttachmentUpload upload,
        Action<AttachmentTransferProgress> progress, CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.UploadOwnedAttachmentAsync(workspaceId, upload, progress, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task<System.Collections.Generic.IReadOnlyList<TaskStepDto>> ReadOwnedStepsAsync(int workspaceId, int taskId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.ReadOwnedStepsAsync(workspaceId, taskId, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task<System.Collections.Generic.IReadOnlyList<TaskAttachmentDto>> ReadOwnedAttachmentsAsync(int workspaceId, int taskId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.ReadOwnedAttachmentsAsync(workspaceId, taskId, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task<TaskStepDto> SaveOwnedStepAsync(int workspaceId, TaskStepDto step,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.SaveOwnedStepAsync(workspaceId, step, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task<BoardEditorConfiguration> ReadLegacyBoardConfigurationAsync(int workspaceId, int boardId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.ReadLegacyBoardConfigurationAsync(workspaceId, boardId, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task<bool> SupportsBoardTaskPagesAsync(int workspaceId, CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.SupportsBoardTaskPagesAsync(workspaceId, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task<BoardEditorConfiguration> ReadEditorConfigurationAsync(int workspaceId, int boardId, CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.ReadEditorConfigurationAsync(workspaceId, boardId, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task<TaskDto> SaveOwnedTaskAsync(int workspaceId, TaskDto task, CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.SaveOwnedTaskAsync(workspaceId, task, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task<MoveTaskResultDto> MoveOwnedTaskAsync(int workspaceId, int boardId, int taskId, MoveTaskRequestDto request,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.MoveOwnedTaskAsync(workspaceId, boardId, taskId, request, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task DeleteOwnedTaskAsync(int workspaceId, int taskId, CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        await cloud.DeleteOwnedTaskAsync(workspaceId, taskId, cancellationToken, account);
        RequireCloud();
    }

    public async Task DeleteOwnedStepAsync(int workspaceId, int taskId, int stepId, CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        await cloud.DeleteOwnedStepAsync(workspaceId, taskId, stepId, cancellationToken, account);
        RequireCloud();
    }

    public async Task ArchiveOwnedTaskAsync(int workspaceId, int taskId, CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        await cloud.ArchiveOwnedTaskAsync(workspaceId, taskId, cancellationToken, account);
        RequireCloud();
    }

    public async Task<PageDto<BoardColumnSummaryDto>> ReadBoardColumnsPageAsync(int workspaceId, int boardId,
        TaskSearchOptions query, PageRequest page, CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.ReadBoardColumnsPageAsync(workspaceId, boardId, query, page, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task<PageDto<TaskNoteVersionDto>> ReadNoteHistoryPageAsync(int workspaceId, int taskId, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account, int? anchorNoteVersionId = null,
        int? beforeNoteVersionId = null)
    {
        RequireCloud();
        var result = await cloud.ReadNoteHistoryPageAsync(workspaceId, taskId, page, cancellationToken, account,
            anchorNoteVersionId, beforeNoteVersionId);
        RequireCloud();
        return result;
    }

    public async Task<bool> SupportsTaskPagesAsync(int workspaceId, CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.SupportsTaskPagesAsync(workspaceId, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task<PageDto<TaskSummaryDto>> ReadTasksPageAsync(int workspaceId, TaskSearchOptions query, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.ReadTasksPageAsync(workspaceId, query, page, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task<TaskMetadataDto> ReadTaskMetadataAsync(int workspaceId, int taskId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.ReadTaskMetadataAsync(workspaceId, taskId, cancellationToken, account);
        RequireCloud();
        return result;
    }
}
