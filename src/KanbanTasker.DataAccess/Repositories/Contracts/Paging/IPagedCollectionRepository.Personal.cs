using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public sealed record PersonalTaskViewWindow(DateTimeOffset AsOf, DateTimeOffset DayStart,
    DateTimeOffset DayEnd, DateTimeOffset TodayLastSecond, DateTimeOffset UpcomingEnd);

public partial interface IPagedCollectionRepository
{
    Task<AgendaGroupsSummaryDto> ReadPersonalSummaryAsync(CollectionPageRead read, AgendaGroupsQuery query,
        PersonalTaskViewWindow window, CancellationToken token);
    Task<CollectionPageResult<AgendaGroupDto>> ReadPersonalGroupsAsync(CollectionPageRead read, AgendaGroupsQuery query,
        PersonalTaskViewWindow window, CancellationToken token);
    Task<CollectionPageResult<AgendaTaskDto>> ReadPersonalGroupTasksAsync(CollectionPageRead read, AgendaGroupsQuery query,
        PersonalTaskViewWindow window, string groupKey, CancellationToken token);
    Task<CollectionPageResult<AgendaBoardSummaryDto>> ReadPersonalBoardsAsync(CollectionPageRead read,
        AgendaBoardsQuery query, CancellationToken token);
}
