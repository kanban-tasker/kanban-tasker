using System.Globalization;

namespace KanbanTasker.DataAccess.Queries;

public static class TaskCalendarFunctions
{
    public static int? DayKey(DateTimeOffset? dueAt, DateTimeOffset? startAt, DateTimeOffset? endAt, string timeZone) =>
        throw new InvalidOperationException("Task calendar grouping must execute in the database.");

    public static int? SqliteDayKey(string? dueAt, string? startAt, string? endAt, string timeZone)
    {
        if (dueAt is null) return null;
        var due = DateTimeOffset.Parse(dueAt, CultureInfo.InvariantCulture);
        var date = startAt is null && endAt is null && due.UtcDateTime.TimeOfDay == TimeSpan.Zero
            ? due.UtcDateTime.Date
            : TimeZoneInfo.ConvertTime(due, TimeZoneInfo.FindSystemTimeZoneById(timeZone)).Date;
        return date.Year * 10000 + date.Month * 100 + date.Day;
    }
}
