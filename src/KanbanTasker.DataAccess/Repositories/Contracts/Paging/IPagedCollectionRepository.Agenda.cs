using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public partial interface IPagedCollectionRepository
{
    Task<TodaySummaryDto> ReadTodaySummaryAsync(int accountId, int workspaceId, DateTimeOffset dayStart,
        CancellationToken cancellationToken, bool includeTaskBootstrap = false);

    Task<CollectionPageResult<AgendaTaskDto>> ReadAgendaTasksAsync(CollectionPageRead read, string section,
        AgendaQuery query, CancellationToken cancellationToken);
}
