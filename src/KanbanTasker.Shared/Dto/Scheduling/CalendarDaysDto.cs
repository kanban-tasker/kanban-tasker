using KanbanTasker.Shared.Enums;

namespace KanbanTasker.Shared.Dto;

public sealed class CalendarDaysQuery
{
    public AgendaScope Scope { get; set; } = AgendaScope.Current;
    public int? WorkspaceId { get; set; }
    public DateOnly? FromDate { get; set; }
    public DateOnly? ToDate { get; set; }
    public string TimeZoneId { get; set; } = string.Empty;
    public CalendarDayBasis DayBasis { get; set; } = CalendarDayBasis.CivilDueDate;
    public string? CollectionVersion { get; set; }
    /// <summary>Optional inclusive scroll anchor for a day-task page, not the day-count summary.</summary>
    public int? AnchorTaskId { get; set; }
    /// <summary>Exclusive real-ID seek for the nearest preceding day-task rows, returned in display order.</summary>
    public int? BeforeTaskId { get; set; }
    /// <summary>raw-due preserves API order; effective-due places date-only items at local day end; raw-due-priority adds standard priority for equal raw due dates.</summary>
    public string Sort { get; set; } = "raw-due";
}

public sealed record CalendarDayCountDto(DateOnly Date, long TotalCount);

public sealed record CalendarDaysSummaryDto(IReadOnlyList<CalendarDayCountDto> Days, string CollectionVersion);
