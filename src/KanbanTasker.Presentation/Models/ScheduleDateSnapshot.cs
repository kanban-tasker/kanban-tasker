namespace KanbanTasker.Presentation.Models;

/// <summary>Retains an untouched instant while validating only edited civil date/time inputs.</summary>
public sealed record ScheduleDateSnapshot(DateTimeOffset? Instant, DateTimeOffset? Date, TimeSpan Time, bool AllDay = false)
{
    public DateTimeOffset? Resolve(DateTimeOffset? date, TimeSpan time, bool allDay = false, TimeZoneInfo? timeZone = null)
    {
        if (Date?.Date == date?.Date && Time == time && AllDay == allDay) return Instant;
        if (date is null) return null;
        return allDay
            ? new DateTimeOffset(date.Value.Year, date.Value.Month, date.Value.Day, 0, 0, 0, TimeSpan.Zero)
            : TaskDatePresentation.ResolveLocalDateAndTime(date, time, timeZone);
    }
}
