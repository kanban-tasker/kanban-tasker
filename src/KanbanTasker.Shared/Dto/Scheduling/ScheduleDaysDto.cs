namespace KanbanTasker.Shared.Dto;

public sealed class ScheduleDaysQuery
{
    public DateOnly? FromDate { get; set; }
    public DateOnly? ToDate { get; set; }
    public string TimeZoneId { get; set; } = string.Empty;
}

public sealed record ScheduleDaysSummaryDto(Guid ProjectionId, IReadOnlyList<CalendarDayCountDto> Days, string CollectionVersion);
