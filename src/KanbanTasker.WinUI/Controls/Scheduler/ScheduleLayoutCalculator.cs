using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Presentation.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace KanbanTasker.WinUI.Controls.Scheduler;

public static class ScheduleLayoutCalculator
{
    public const double HourHeight = 64;
    public const double StackedCardHeight = 28;
    public const double StackedCardGap = 4;
    public const double StackedCardStep = StackedCardHeight + StackedCardGap;
    private const int MinutesPerDay = 24 * 60;
    private const int MarkerLayoutMinutes = 30;
    private const double MinBlockHeight = 24;
    private const int DenseLaneThreshold = 2;

    public static ScheduleTimeScale BuildDefaultTimeScale() =>
        BuildTimeScale([], [DateOnly.FromDateTime(DateTime.Today)]);

    public static ScheduleTimeScale BuildTimeScale(
        IEnumerable<ScheduleOccurrenceDto> occurrences,
        IEnumerable<DateOnly> days,
        TimeZoneInfo? timeZone = null)
    {
        var zone = timeZone ?? TimeZoneInfo.Local;
        var occurrenceList = occurrences.ToList();
        var packedStartCounts = new Dictionary<int, int>();
        foreach (var day in days)
        {
            foreach (var group in BuildOverlapGroups(GetTimedOccurrencesForDay(occurrenceList, day, zone)))
            {
                var assigned = AssignLanes(group);
                var startCounts = GetStartCounts(group);
                if (!ShouldPackGroup(GetLaneCount(assigned), startCounts, group))
                {
                    continue;
                }

                foreach (var (minute, count) in startCounts)
                {
                    packedStartCounts[minute] = Math.Max(packedStartCounts.GetValueOrDefault(minute), count);
                }
            }
        }

        var boundaries = new SortedSet<int> { 0, MinutesPerDay };
        for (var hour = 1; hour < 24; hour++)
        {
            boundaries.Add(hour * 60);
        }

        foreach (var minute in packedStartCounts.Keys)
        {
            boundaries.Add(minute);
        }

        var sorted = boundaries.ToList();
        var segments = new List<ScheduleTimeSegment>();
        var cursor = 0d;
        for (var index = 0; index < sorted.Count - 1; index++)
        {
            var startMinute = sorted[index];
            var endMinute = sorted[index + 1];
            var baseHeight = (endMinute - startMinute) / 60d * HourHeight;
            var stackCount = packedStartCounts.GetValueOrDefault(startMinute);
            var requiredHeight = stackCount > 0 ? (stackCount * StackedCardStep) + StackedCardGap : 0;
            var height = Math.Max(baseHeight, requiredHeight);
            segments.Add(new ScheduleTimeSegment
            {
                StartMinute = startMinute,
                EndMinute = endMinute,
                Top = cursor,
                Height = height
            });
            cursor += height;
        }

        var scale = new ScheduleTimeScale
        {
            Segments = segments,
            Ticks = [],
            TotalHeight = cursor
        };
        var ticks = sorted
            .Where(minute => minute < MinutesPerDay)
            .Where(minute => minute % 60 == 0 || packedStartCounts.ContainsKey(minute))
            .Select(minute => new ScheduleTimeTick
            {
                Minute = minute,
                Top = MapMinuteToTop(scale, minute),
                Label = DateTime.Today.AddMinutes(minute).ToString(minute % 60 == 0 ? "h tt" : "h:mm tt"),
                IsMinor = minute % 60 != 0
            })
            .ToList();

        return new ScheduleTimeScale
        {
            Segments = segments,
            Ticks = ticks,
            TotalHeight = cursor
        };
    }

    public static IReadOnlyList<ScheduleVisualOccurrence> BuildTimedLayout(
        IEnumerable<ScheduleOccurrenceDto> occurrences,
        DateOnly day,
        ScheduleTimeScale? timeScale = null,
        TimeZoneInfo? timeZone = null)
    {
        var zone = timeZone ?? TimeZoneInfo.Local;
        timeScale ??= BuildTimeScale(occurrences, [day], zone);
        var timed = GetTimedOccurrencesForDay(occurrences, day, zone);

        var visuals = new List<ScheduleVisualOccurrence>();
        foreach (var group in BuildOverlapGroups(timed))
        {
            var assigned = AssignLanes(group);
            var startCounts = GetStartCounts(group);
            var assignedLaneCount = GetLaneCount(assigned);
            var isPackedGroup = ShouldPackGroup(assignedLaneCount, startCounts, group);
            var stackIndexes = GetStackIndexes(group);

            foreach (var (interval, lane) in assigned)
            {
                var (occurrence, startMinute, endMinute) = interval;
                var top = startMinute / 60d * HourHeight;
                var height = Math.Max(MinBlockHeight, (endMinute - startMinute) / 60d * HourHeight);
                var stackIndex = stackIndexes[interval];
                var stackCount = startCounts.GetValueOrDefault(startMinute, 1);
                var displayStart = MapMinuteToTop(timeScale, startMinute);
                var displayEnd = MapMinuteToTop(timeScale, endMinute);
                var displayTop = isPackedGroup
                    ? displayStart + 2 + (stackIndex * StackedCardStep)
                    : displayStart + 2;
                var isPointMarker = occurrence.Kind != ScheduleOccurrenceKind.WorkBlock;
                var displayHeight = isPackedGroup || isPointMarker
                    ? StackedCardHeight
                    : Math.Max(22, displayEnd - displayStart - 4);
                var laneCount = isPackedGroup ? 1 : assignedLaneCount;
                visuals.Add(new ScheduleVisualOccurrence
                {
                    Occurrence = occurrence,
                    Day = day,
                    Top = top,
                    Height = height,
                    DisplayTop = displayTop,
                    DisplayHeight = displayHeight,
                    LeftPercent = isPackedGroup ? 0 : lane / (double)laneCount,
                    WidthPercent = isPackedGroup ? 1 : 1d / laneCount,
                    Lane = isPackedGroup ? 0 : lane,
                    LaneCount = laneCount,
                    IsPacked = isPackedGroup,
                    StackIndex = stackIndex,
                    StackCount = stackCount,
                    StackRowIndex = stackIndex,
                    StackRowCount = stackCount
                });
            }
        }

        return visuals;
    }

    // The two offsets of a repeated hour share one row on the wall-clock grid.
    // Assign lanes and draw from the same projected interval.
    private sealed record GridInterval(ScheduleOccurrenceDto Occurrence, int StartMinute, int EndMinute);

    private static IReadOnlyList<GridInterval> GetTimedOccurrencesForDay(
        IEnumerable<ScheduleOccurrenceDto> occurrences, DateOnly day, TimeZoneInfo zone)
    {
        var (dayStart, dayEnd) = ScheduleVisibleRange.For(day, ScheduleViewMode.Day, zone);
        if (dayStart == dayEnd) return [];
        return occurrences
            .Where(item => !item.IsAllDay && item.IntersectsWindow(dayStart, dayEnd))
            .SelectMany(item => WallIntervals(item, dayStart, dayEnd, zone))
            .OrderBy(item => item.StartMinute)
            .ThenByDescending(item => item.EndMinute)
            .ThenBy(item => item.Occurrence.StartsAt)
            .ThenBy(item => item.Occurrence.Title)
            .ToList();
    }

    private static IEnumerable<GridInterval> WallIntervals(
        ScheduleOccurrenceDto item, DateTimeOffset dayStart, DateTimeOffset dayEnd, TimeZoneInfo zone)
    {
        var from = Math.Max(item.StartsAt.UtcTicks, dayStart.UtcTicks);
        var to = Math.Min(item.EndsAt.UtcTicks, dayEnd.UtcTicks);
        DateTimeOffset Clock(long ticks) => TimeZoneInfo.ConvertTime(new DateTimeOffset(ticks, TimeSpan.Zero), zone);
        var first = Clock(from);
        var startMinute = MinuteOfDay(first, dayStart);
        if (item.Kind != ScheduleOccurrenceKind.WorkBlock)
        {
            // Reserve the marker's card space in wall minutes on its start day.
            yield return new(item, startMinute, Math.Min(MinutesPerDay, startMinute + MarkerLayoutMinutes));
            yield break;
        }
        var last = Clock(Math.Max(from, to - 1)); // Exclusive end may be the rollback itself.
        var endMinute = MinuteOfDay(last, dayStart) + 1;
        if (first.Offset <= last.Offset)
        {
            yield return new(item, startMinute, endMinute);
            yield break;
        }

        var lo = from;
        var hi = last.UtcTicks;
        while (hi - lo > 1)
        {
            var mid = lo + (hi - lo) / 2;
            if (Clock(mid).Offset == first.Offset) lo = mid;
            else hi = mid;
        }
        var after = MinuteOfDay(Clock(hi), dayStart);
        var before = MinuteOfDay(Clock(hi - 1), dayStart) + 1;
        if (endMinute < startMinute)
        {
            yield return new(item, after, endMinute);
            yield return new(item, startMinute, before);
        }
        else
        {
            yield return new(item, Math.Min(startMinute, after), Math.Max(before, endMinute));
        }
    }

    private static IReadOnlyList<(GridInterval Interval, int Lane)> AssignLanes(IReadOnlyList<GridInterval> group)
    {
        var lanes = new List<int>();
        var assigned = new List<(GridInterval Interval, int Lane)>();
        foreach (var occurrence in group)
        {
            var lane = FindLane(lanes, occurrence.StartMinute);
            if (lane == lanes.Count)
            {
                lanes.Add(occurrence.EndMinute);
            }
            else
            {
                lanes[lane] = occurrence.EndMinute;
            }

            assigned.Add((occurrence, lane));
        }

        return assigned;
    }

    private static int GetLaneCount(IReadOnlyList<(GridInterval Interval, int Lane)> assigned) =>
        assigned.Count == 0 ? 1 : assigned.Max(item => item.Lane) + 1;

    private static Dictionary<int, int> GetStartCounts(
        IEnumerable<GridInterval> occurrences)
    {
        var counts = new Dictionary<int, int>();
        foreach (var occurrence in occurrences)
        {
            var minute = occurrence.StartMinute;
            counts[minute] = counts.TryGetValue(minute, out var current) ? current + 1 : 1;
        }

        return counts;
    }

    private static Dictionary<GridInterval, int> GetStackIndexes(
        IEnumerable<GridInterval> occurrences)
    {
        var counts = new Dictionary<int, int>();
        var indexes = new Dictionary<GridInterval, int>();
        foreach (var occurrence in occurrences)
        {
            var minute = occurrence.StartMinute;
            var index = counts.GetValueOrDefault(minute);
            indexes[occurrence] = index;
            counts[minute] = index + 1;
        }

        return indexes;
    }

    private static bool ShouldPackGroup(
        int laneCount,
        IReadOnlyDictionary<int, int> startCounts,
        IEnumerable<GridInterval> occurrences)
    {
        var densestStart = startCounts.Count == 0 ? 1 : startCounts.Values.Max();
        return laneCount > DenseLaneThreshold || densestStart > DenseLaneThreshold || HasStackedPointMarkers(occurrences);
    }

    private static bool HasStackedPointMarkers(IEnumerable<GridInterval> occurrences)
    {
        var pointCounts = new Dictionary<int, int>();
        foreach (var occurrence in occurrences)
        {
            if (occurrence.Occurrence.Kind == KanbanTasker.Shared.Enums.ScheduleOccurrenceKind.WorkBlock)
            {
                continue;
            }

            var minute = occurrence.StartMinute;
            var count = pointCounts.GetValueOrDefault(minute) + 1;
            if (count > 1)
            {
                return true;
            }

            pointCounts[minute] = count;
        }

        return false;
    }

    private static IReadOnlyList<IReadOnlyList<GridInterval>> BuildOverlapGroups(IReadOnlyList<GridInterval> occurrences)
    {
        var groups = new List<IReadOnlyList<GridInterval>>();
        var current = new List<GridInterval>();
        int? currentEnd = null;
        foreach (var occurrence in occurrences)
        {
            if (current.Count > 0 && currentEnd is { } end && occurrence.StartMinute >= end)
            {
                groups.Add(current);
                current = [];
                currentEnd = null;
            }

            current.Add(occurrence);
            currentEnd = currentEnd is null || occurrence.EndMinute > currentEnd ? occurrence.EndMinute : currentEnd;
        }

        if (current.Count > 0)
        {
            groups.Add(current);
        }

        return groups;
    }

    private static int FindLane(IReadOnlyList<int> lanes, int startsAt)
    {
        for (var i = 0; i < lanes.Count; i++)
        {
            if (startsAt >= lanes[i])
            {
                return i;
            }
        }

        return lanes.Count;
    }

    public static double MapMinuteToTop(ScheduleTimeScale scale, double minute)
    {
        var clamped = Math.Max(0, Math.Min(MinutesPerDay, minute));
        var segment = scale.Segments.FirstOrDefault(item => clamped >= item.StartMinute && clamped < item.EndMinute)
            ?? scale.Segments.LastOrDefault();
        if (segment is null)
        {
            return clamped / 60d * HourHeight;
        }

        var segmentMinutes = Math.Max(1, segment.EndMinute - segment.StartMinute);
        return segment.Top + ((clamped - segment.StartMinute) / segmentMinutes * segment.Height);
    }

    public static double MapTopToMinute(ScheduleTimeScale scale, double top)
    {
        var clamped = Math.Max(0, Math.Min(scale.TotalHeight, top));
        var segment = scale.Segments.FirstOrDefault(item => clamped >= item.Top && clamped < item.Top + item.Height)
            ?? scale.Segments.LastOrDefault();
        if (segment is null)
        {
            return 0;
        }

        var ratio = segment.Height <= 0 ? 0 : (clamped - segment.Top) / segment.Height;
        return Math.Max(0, Math.Min(MinutesPerDay - 1, segment.StartMinute + (ratio * (segment.EndMinute - segment.StartMinute))));
    }

    private static int MinuteOfDay(DateTimeOffset value, DateTimeOffset dayStart) =>
        // The ViewModel supplies display-zone clocks. Use wall time on the fixed
        // 24-hour grid, independently of the elapsed length of a DST day.
        Math.Clamp((int)((value.DateTime - dayStart.Date).Ticks / TimeSpan.TicksPerMinute), 0, MinutesPerDay - 1);
}
