using KanbanTasker.Shared.Enums;

namespace KanbanTasker.Presentation.Models;

public static class ScheduleVisibleRange
{
    public static string? ProjectionTimeZoneId(TimeZoneInfo zone)
    {
        // Windows keeps the zone ID when the user disables its daylight adjustment.
        // Omitting that ID selects the scheduler's fixed-offset contract (From.Offset).
        if (!zone.SupportsDaylightSavingTime && TimeZoneInfo.TryFindSystemTimeZoneById(zone.Id, out var registered)
            && !zone.HasSameRules(registered))
            return null;
        return zone.Id;
    }

    public static (DateTimeOffset From, DateTimeOffset To) For(DateOnly selected, ScheduleViewMode mode, TimeZoneInfo zone)
    {
        var (start, days) = CivilWindow(selected, mode);
        return (StartOfDay(start, zone), StartOfDay(start.AddDays(days), zone));
    }

    public static IReadOnlyList<DateOnly> Days(DateOnly selected, ScheduleViewMode mode)
    {
        var (start, count) = CivilWindow(selected, mode);
        return Enumerable.Range(0, count).Select(start.AddDays).ToList();
    }

    private static (DateOnly Start, int Days) CivilWindow(DateOnly selected, ScheduleViewMode mode)
    {
        var start = mode == ScheduleViewMode.Month ? new DateOnly(selected.Year, selected.Month, 1) : selected;
        if (mode != ScheduleViewMode.Day) start = start.AddDays(-(int)start.DayOfWeek);
        var days = mode switch { ScheduleViewMode.Day => 1, ScheduleViewMode.Month => 42, ScheduleViewMode.WorkWeek => 5, _ => 7 };
        if (mode == ScheduleViewMode.WorkWeek) start = start.AddDays(1);
        return (start, days);
    }

    public static DateTimeOffset StartOfDay(DateOnly date, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        // Some regions advance their clocks at midnight or skip an entire civil day.
        for (var minute = 0; minute <= 1440; minute++, local = local.AddMinutes(1))
        {
            if (zone.IsInvalidTime(local)) continue;
            var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
            var instant = new DateTimeOffset(local, offset);
            if (TimeZoneInfo.ConvertTime(instant, zone).DateTime == local) return instant;
        }
        throw new ArgumentException("The selected day has no valid timezone boundary.", nameof(date));
    }
}
