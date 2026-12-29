using System.Globalization;

namespace KanbanTasker.DataAccess.Queries;

public static class TaskDueSortFunctions
{
    private static readonly Dictionary<string, TimeZoneInfo> Zones = new(StringComparer.Ordinal);
    private static readonly object ZoneGate = new();

    public static long? SortTicks(DateTimeOffset? dueAt, DateTimeOffset? startAt, DateTimeOffset? endAt, string timeZone) =>
        throw new InvalidOperationException("Task due ordering must execute in the database.");

    public static long? SqliteSortTicks(string? dueAt, string? startAt, string? endAt, string timeZone)
    {
        if (dueAt is null) return null;
        var due = DateTimeOffset.Parse(dueAt, CultureInfo.InvariantCulture);
        if (startAt is not null || endAt is not null || due.UtcDateTime.TimeOfDay != TimeSpan.Zero)
            return due.UtcTicks;
        TimeZoneInfo zone;
        lock (ZoneGate)
        {
            if (!Zones.TryGetValue(timeZone, out zone!))
            {
                zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
                if (Zones.Count < 128) Zones.Add(timeZone, zone);
            }
        }
        var localEnd = DateTime.SpecifyKind(due.UtcDateTime.Date.AddDays(1).AddMilliseconds(-1), DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(localEnd, zone).Ticks;
    }
}
