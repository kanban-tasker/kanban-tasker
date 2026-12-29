using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IAdminObservabilityRepository
{
    Task<AdminOverviewDto> OverviewAsync(CancellationToken ct);
    Task<AdminReadPageDto<AdminAuditDto>> AuditAsync(AdminReadFilter filter, CancellationToken ct);
    Task<AdminAuditDto?> AuditDetailAsync(long id, CancellationToken ct);
    Task<IReadOnlyList<AdminIdentityDto>> IdentitiesAsync(int id, CancellationToken ct);
    Task<AdminUsageDto> UsageAsync(int id, CancellationToken ct);
    Task<AdminReadPageDto<AdminOperationDto>> OperationsAsync(string kind, AdminReadFilter filter, int graceSeconds, CancellationToken ct);
    Task<AdminOperationDto?> OperationAsync(string kind, string id, int graceSeconds, CancellationToken ct);
    Task<AdminDeploymentActivityDto> DeploymentActivityAsync(int reminderGrace, int exportGrace, int cleanupGrace, CancellationToken ct);
    Task<AdminOperationsSummaryDto> OperationsSummaryAsync(int reminderGrace, int exportGrace, int cleanupGrace, CancellationToken ct);
    Task<AdminReadPageDto<AdminTagCatalogStateDto>> TagCatalogAsync(AdminTagCatalogFilter filter, CancellationToken ct);
    Task<AdminReadPageDto<AdminListItemTagProjectionStateDto>> ListItemTagProjectionAsync(AdminListItemTagProjectionFilter filter, CancellationToken ct);
    Task RecordAsync(string action, string? targetType, string? targetKey, string outcome, CancellationToken ct);
}
