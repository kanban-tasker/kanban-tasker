using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public partial interface IPagedCollectionRepository
{
    Task<CalendarDaysSummaryDto> ReadCalendarDaysAsync(int accountId, CalendarDaysQuery query, CancellationToken cancellationToken);

    Task<CollectionPageResult<AgendaTaskDto>> ReadCalendarDayTasksAsync(CollectionPageRead read,
        CalendarDaysQuery query, DateOnly date, CancellationToken cancellationToken);
}
