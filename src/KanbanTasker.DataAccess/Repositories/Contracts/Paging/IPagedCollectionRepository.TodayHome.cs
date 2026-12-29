using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public partial interface IPagedCollectionRepository
{
    Task<TodaySummaryDto> ReadTodayHomeSummaryAsync(CollectionPageRead read, TodayHomeWindow window,
        CancellationToken cancellationToken, bool includeBootstrap = false);
    Task<CollectionPageResult<AgendaTaskDto>> ReadTodayHomeTasksAsync(CollectionPageRead read, string section,
        TodayHomeWindow window, int? anchorTaskId, int? beforeTaskId, CancellationToken cancellationToken);
    Task<CollectionPageResult<AgendaListItemDto>> ReadTodayHomeListItemsAsync(CollectionPageRead read, TodayHomeWindow window,
        int? anchorItemId, int? beforeItemId, CancellationToken cancellationToken);
}
