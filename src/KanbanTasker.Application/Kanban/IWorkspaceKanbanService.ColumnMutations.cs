using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Kanban;

public partial interface IWorkspaceKanbanService
{
    Task<ColumnMutationResultDto> WriteColumnAsync(int workspaceId, int boardId, ColumnWriteRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ColumnMutationResultDto> MoveColumnAsync(int workspaceId, int boardId, int columnId,
        ColumnPositionRequestDto request, CancellationToken cancellationToken = default);

    Task<ColumnMutationResultDto> RemoveColumnAsync(int workspaceId, int boardId, int columnId,
        ColumnDeleteRequestDto request, CancellationToken cancellationToken = default);

    Task<ColumnMutationResultDto> ReorderColumnsIncrementalAsync(int workspaceId, int boardId,
        ColumnOrderRequestDto request, CancellationToken cancellationToken = default);
}
