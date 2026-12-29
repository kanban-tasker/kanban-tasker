using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Workspaces;

public interface IWorkspaceImportService
{
    Task<WorkspaceImportCapacityDto> GetCapacityAsync(CancellationToken cancellationToken = default);
    Task<WorkspaceImportOperationResponseDto> ImportOperationAsync(WorkspaceImportOperationRequestDto request, CancellationToken cancellationToken = default);
    Task<WorkspaceImportOperationResponseDto?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default);

    Task<WorkspaceImportResponseDto> ImportAsync(
        WorkspaceImportRequestDto request,
        CancellationToken cancellationToken = default);
}
