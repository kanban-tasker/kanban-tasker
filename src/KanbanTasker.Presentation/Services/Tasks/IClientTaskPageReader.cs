using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using KanbanTasker.Api.Client;

namespace KanbanTasker.Presentation.Services;

public interface IClientTaskPageReader
{
    Task<bool> SupportsTaskPagesAsync(int workspaceId, CancellationToken cancellationToken, ClientBillingAccountContext account);

    Task<PageDto<TaskSummaryDto>> ReadTasksPageAsync(int workspaceId, TaskSearchOptions query, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account);

    Task<TaskMetadataDto> ReadTaskMetadataAsync(int workspaceId, int taskId,
        CancellationToken cancellationToken, ClientBillingAccountContext account);
}

public interface IClientBoardTaskPageReader : IClientTaskPageReader
{
    Task<PageDto<BoardColumnSummaryDto>> ReadBoardColumnsPageAsync(int workspaceId, int boardId,
        TaskSearchOptions query, PageRequest page, CancellationToken cancellationToken, ClientBillingAccountContext account);
}

public interface IClientBoardAnchorPageReader
{
    Task<PageDto<BoardColumnSummaryDto>> ReadAnchoredBoardColumnsPageAsync(int workspaceId, int boardId,
        TaskSearchOptions query, PageRequest page, BoardColumnPageAnchor anchor,
        CancellationToken cancellationToken, ClientBillingAccountContext account);
}

public interface IClientEffectiveBoardPageReader
{
    Task<PageDto<BoardColumnSummaryDto>> ReadEffectiveBoardColumnsPageAsync(int workspaceId, int boardId,
        TaskSearchOptions query, PageRequest page, int? anchorColumnId, int? beforeColumnId,
        CancellationToken cancellationToken, ClientBillingAccountContext account);
}

public sealed record BoardEditorConfiguration(IReadOnlyList<ColumnDto> Columns, IReadOnlyList<TaskTagDto> Tags);
public sealed record BoardTaskAttachmentUpload(int TaskId, Stream Content, string FileName, string ContentType, string ClientUploadId);

public interface IClientTaskChildSession
{
    Task<PageDto<TaskStepDto>> ReadStepsPageAsync(int workspaceId, int taskId, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account, int? anchorStepId = null, int? beforeStepId = null);
    Task<PageDto<TaskAttachmentDto>> ReadAttachmentsPageAsync(int workspaceId, int taskId, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account, int? anchorAttachmentId = null, int? beforeAttachmentId = null);
    Task<TaskStepDto> ReadOwnedStepAsync(int workspaceId, int taskId, int stepId,
        CancellationToken cancellationToken, ClientBillingAccountContext account);
    Task<TaskStepAppendResultDto> AppendOwnedStepAsync(int workspaceId, int taskId, TaskStepAppendRequestDto request,
        CancellationToken cancellationToken, ClientBillingAccountContext account);
}

public interface IClientColumnMutationSession
{
    Task<ColumnMutationResultDto> WriteOwnedColumnAsync(int workspaceId, int boardId, ColumnWriteRequestDto request,
        CancellationToken cancellationToken, ClientBillingAccountContext account);
    Task<ColumnMutationResultDto> ReorderOwnedColumnsAsync(int workspaceId, int boardId, ColumnOrderRequestDto request,
        CancellationToken cancellationToken, ClientBillingAccountContext account);
    Task<ColumnMutationResultDto> RemoveOwnedColumnAsync(int workspaceId, int boardId, int columnId, ColumnDeleteRequestDto request,
        CancellationToken cancellationToken, ClientBillingAccountContext account);
}

public interface IClientBoardTaskSession : IClientBoardTaskPageReader
{
    Task<BoardEditorConfiguration> ReadLegacyBoardConfigurationAsync(int workspaceId, int boardId,
        CancellationToken cancellationToken, ClientBillingAccountContext account);
    Task<IReadOnlyList<TaskDto>> ReadLegacyBoardTasksAsync(int workspaceId, int boardId, bool includeArchived,
        CancellationToken cancellationToken, ClientBillingAccountContext account);
    Task<bool> SupportsBoardTaskPagesAsync(int workspaceId, CancellationToken cancellationToken, ClientBillingAccountContext account);
    Task<BoardEditorConfiguration> ReadEditorConfigurationAsync(int workspaceId, int boardId, CancellationToken cancellationToken, ClientBillingAccountContext account);
    Task<TaskDto> SaveOwnedTaskAsync(int workspaceId, TaskDto task, CancellationToken cancellationToken, ClientBillingAccountContext account);
    Task<MoveTaskResultDto> MoveOwnedTaskAsync(int workspaceId, int boardId, int taskId, MoveTaskRequestDto request,
        CancellationToken cancellationToken, ClientBillingAccountContext account);
    Task DeleteOwnedTaskAsync(int workspaceId, int taskId, CancellationToken cancellationToken, ClientBillingAccountContext account);
    Task ArchiveOwnedTaskAsync(int workspaceId, int taskId, CancellationToken cancellationToken, ClientBillingAccountContext account);
    Task<IReadOnlyList<TaskStepDto>> ReadOwnedStepsAsync(int workspaceId, int taskId, CancellationToken cancellationToken, ClientBillingAccountContext account);
    Task<IReadOnlyList<TaskAttachmentDto>> ReadOwnedAttachmentsAsync(int workspaceId, int taskId, CancellationToken cancellationToken, ClientBillingAccountContext account);
    Task DeleteOwnedStepAsync(int workspaceId, int taskId, int stepId, CancellationToken cancellationToken, ClientBillingAccountContext account);
    Task<TaskStepDto> SaveOwnedStepAsync(int workspaceId, TaskStepDto step, CancellationToken cancellationToken, ClientBillingAccountContext account);
    Task<TaskStepDto> SetOwnedStepCompletionAsync(int workspaceId, TaskStepDto step, CancellationToken cancellationToken, ClientBillingAccountContext account) =>
        throw new NotSupportedException("Safe checklist completion is unavailable.");
    Task<TaskAttachmentDto> UploadOwnedAttachmentAsync(int workspaceId, BoardTaskAttachmentUpload upload,
        Action<AttachmentTransferProgress> progress, CancellationToken cancellationToken, ClientBillingAccountContext account);
    Task DeleteOwnedAttachmentAsync(int workspaceId, int taskId, int attachmentId,
        CancellationToken cancellationToken, ClientBillingAccountContext account);
    Task DownloadOwnedAttachmentAsync(int workspaceId, int taskId, int attachmentId, System.IO.Stream destination,
        CancellationToken cancellationToken, ClientBillingAccountContext account);
}
