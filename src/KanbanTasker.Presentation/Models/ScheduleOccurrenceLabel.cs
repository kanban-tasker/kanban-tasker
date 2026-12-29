using System.Globalization;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;

namespace KanbanTasker.Presentation.Models;

public readonly record struct ScheduleOccurrenceLabel(string Text, bool IncludesDates = false)
{
    public static ScheduleOccurrenceLabel Create(ScheduleOccurrenceDto item, TimeZoneInfo zone, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var prefix = item.Kind switch
        {
            ScheduleOccurrenceKind.Start => "Start",
            ScheduleOccurrenceKind.WorkBlock => "Work",
            _ => "Due"
        };
        if (item.IsAllDay)
        {
            if (item.Kind == ScheduleOccurrenceKind.WorkBlock && item.TaskStartAt is { } start && item.TaskEndAt is { } end)
            {
                var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, zone).Date);
                var day = ScheduleVisibleRange.For(date, ScheduleViewMode.Day, zone);
                if (start != day.From || end != day.To)
                    return new($"{prefix} {Range(start, end, zone, "MMM d h:mm tt", culture)}", IncludesDates: true);
            }
            return new($"{prefix} all day");
        }

        if (item.Kind == ScheduleOccurrenceKind.WorkBlock)
            return new($"{prefix} {Range(item.StartsAt, item.EndsAt, zone, "h:mm tt", culture)}");

        var local = TimeZoneInfo.ConvertTime(item.StartsAt, zone);
        return new($"{prefix} {local.ToString(zone.IsAmbiguousTime(local) ? "h:mm tt zzz" : "h:mm tt", culture)}");
    }

    private static string Range(DateTimeOffset start, DateTimeOffset end, TimeZoneInfo zone, string format, CultureInfo culture)
    {
        var first = TimeZoneInfo.ConvertTime(start, zone);
        var last = TimeZoneInfo.ConvertTime(end, zone);
        if (first.Offset != last.Offset || zone.IsAmbiguousTime(first) || zone.IsAmbiguousTime(last))
            format += " zzz";
        return $"{first.ToString(format, culture)}-{last.ToString(format, culture)}";
    }
}
