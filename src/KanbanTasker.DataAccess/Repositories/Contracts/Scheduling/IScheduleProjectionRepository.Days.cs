using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public sealed record ScheduleDayWindow(DateOnly Date, long FromUtcTicks, long ToUtcTicks)
{
    public string? TimeZoneId { get; init; }
}

public partial interface IScheduleProjectionRepository
{
    Task<ScheduleDaysSummaryDto> ReadDaysAsync(int accountId, Guid projectionId, IReadOnlyList<ScheduleDayWindow> days,
        CancellationToken cancellationToken);

    Task<CollectionPageResult<ScheduleOccurrenceDto>> ReadDayPageAsync(int accountId, Guid projectionId,
        IReadOnlyList<ScheduleDayWindow> days, DateOnly date, int pageSize, PagePosition? after, CancellationToken cancellationToken,
        ScheduleOccurrenceSeekQuery? occurrenceSeek = null);
}
