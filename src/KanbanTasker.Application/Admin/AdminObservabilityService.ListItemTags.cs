using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Admin;

public sealed partial class AdminObservabilityService
{
    public Task<AdminReadPageDto<AdminListItemTagProjectionStateDto>> ListItemTagProjectionAsync(
        AdminListItemTagProjectionFilter filter, CancellationToken cancellationToken) =>
        ReadAsync("operations.list-item-tags", null, null,
            () => repository.ListItemTagProjectionAsync(AdminListItemTagProjectionQuery.Normalize(filter), cancellationToken), cancellationToken);
}
