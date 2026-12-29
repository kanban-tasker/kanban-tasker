using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Admin;

public sealed partial class AdminObservabilityService
{
    public Task<AdminReadPageDto<AdminTagCatalogStateDto>> TagCatalogAsync(
        AdminTagCatalogFilter filter, CancellationToken cancellationToken) =>
        ReadAsync("operations.tag-catalog", null, null,
            () => repository.TagCatalogAsync(AdminTagCatalogQuery.Normalize(filter), cancellationToken), cancellationToken);
}
