using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public partial interface IPagedCollectionRepository
{
    Task<AgendaGroupsSummaryDto> ReadAgendaGroupsSummaryAsync(int accountId, int workspaceId,
        AgendaGroupsQuery query, CancellationToken cancellationToken);

    Task<CollectionPageResult<AgendaGroupDto>> ReadAgendaGroupsAsync(CollectionPageRead read,
        AgendaGroupsQuery query, CancellationToken cancellationToken);

    Task<CollectionPageResult<AgendaTaskDto>> ReadAgendaGroupTasksAsync(CollectionPageRead read,
        AgendaGroupsQuery query, string groupKey, CancellationToken cancellationToken);
}
