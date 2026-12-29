using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Workspaces;

public interface IWorkspacePackageExportService
{
    Task<WorkspaceExportJobDto> CreateAsync(int workspaceId, CancellationToken cancellationToken = default);
    Task<WorkspaceExportJobDto> GetAsync(Guid exportId, CancellationToken cancellationToken = default);
    Task<WorkspaceExportDownloadLinkDto> CreateDownloadLinkAsync(Guid exportId, CancellationToken cancellationToken = default);
    Task CancelAsync(Guid exportId, CancellationToken cancellationToken = default);
    Task<int> ProcessDueAsync(string workerId, CancellationToken cancellationToken = default);
    Task<int> CleanupExpiredAsync(CancellationToken cancellationToken = default);
}
