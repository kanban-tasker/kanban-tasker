using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public partial interface IScheduleProjectionRepository
{
    Task<CollectionPageResult<ScheduleFacetDto>> ReadFacetsAsync(int accountId, Guid projectionId, string kind,
        string query, int pageSize, PagePosition? after, CancellationToken cancellationToken);
}
