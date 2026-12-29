using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;

namespace KanbanTasker.Presentation.Models;

public sealed record ScheduleSpan(ScheduleOccurrenceDto Occurrence, int Start, int End, int Lane);

public static class ScheduleSpanLayout
{
    public static bool IsMultiDay(ScheduleOccurrenceDto occurrence, TimeZoneInfo zone) =>
        occurrence.Kind == ScheduleOccurrenceKind.WorkBlock && occurrence.IsAllDay && occurrence.EndsAt > occurrence.StartsAt
        && CivilDate(occurrence.StartsAt, zone) < CivilDate(occurrence.EndsAt.AddTicks(-1), zone);

    public static IReadOnlyList<ScheduleSpan> Build(IEnumerable<ScheduleOccurrenceDto> occurrences,
        DateOnly visibleStart, int dayCount, TimeZoneInfo zone)
    {
        // Equal consecutive boundaries are a skipped civil date. Split spans there so
        // neither the card nor its hit target covers an empty calendar column.
        var boundaries = Enumerable.Range(0, dayCount + 1)
            .Select(offset => ScheduleVisibleRange.StartOfDay(visibleStart.AddDays(offset), zone)).ToArray();
        var candidates = occurrences.Where(item => IsMultiDay(item, zone))
            .SelectMany(item => VisibleSegments(item, boundaries))
            .OrderBy(item => item.Start).ThenByDescending(item => item.End - item.Start)
            .ThenBy(item => item.Occurrence.StartsAt).ThenBy(item => item.Occurrence.Id, StringComparer.Ordinal);
        var lanes = new List<int>();
        var result = new List<ScheduleSpan>();
        foreach (var candidate in candidates)
        {
            var lane = lanes.FindIndex(end => end <= candidate.Start);
            if (lane < 0) { lane = lanes.Count; lanes.Add(candidate.End); }
            else lanes[lane] = candidate.End;
            result.Add(new(candidate.Occurrence, candidate.Start, candidate.End, lane));
        }
        return result;
    }

    private static IEnumerable<(ScheduleOccurrenceDto Occurrence, int Start, int End)> VisibleSegments(
        ScheduleOccurrenceDto item, DateTimeOffset[] boundaries)
    {
        int? start = null;
        for (var day = 0; day < boundaries.Length - 1; day++)
        {
            if (boundaries[day] < boundaries[day + 1] && item.StartsAt < boundaries[day + 1] && item.EndsAt > boundaries[day])
                start ??= day;
            else if (start is { } first)
            {
                yield return (item, first, day);
                start = null;
            }
        }
        if (start is { } last) yield return (item, last, boundaries.Length - 1);
    }

    private static DateOnly CivilDate(DateTimeOffset instant, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime);
}
