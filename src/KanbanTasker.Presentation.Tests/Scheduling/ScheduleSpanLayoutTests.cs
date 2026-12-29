using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class ScheduleSpanLayoutTests
{
    private static readonly TimeZoneInfo Detroit = TimeZoneInfo.FindSystemTimeZoneById("America/Detroit");

    [Theory]
    [InlineData("America/Detroit")]
    [InlineData("Europe/Berlin")]
    [InlineData("Australia/Lord_Howe")]
    [InlineData("Asia/Kathmandu")]
    public void LateMarkersHaveOneMonthCellAndOvernightWorkSpansBoth(string zoneId)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var date = new DateOnly(2026, 11, 12);
        var (start, midnight) = ScheduleVisibleRange.For(date, ScheduleViewMode.Day, zone);
        var (_, end) = ScheduleVisibleRange.For(date.AddDays(1), ScheduleViewMode.Day, zone);
        var anchor = midnight.AddMinutes(-15);
        foreach (var kind in new[] { ScheduleOccurrenceKind.Due, ScheduleOccurrenceKind.Start, ScheduleOccurrenceKind.WorkBlock })
        {
            var occurrence = new ScheduleOccurrenceDto { Kind = kind, StartsAt = anchor, EndsAt = anchor.AddMinutes(30) };
            Assert.True(occurrence.IntersectsWindow(start, midnight));
            Assert.Equal(kind == ScheduleOccurrenceKind.WorkBlock, occurrence.IntersectsWindow(midnight, end));
        }
    }

    [Fact]
    public void MidnightEndIsExclusiveSoOneAllDayTaskDoesNotConsumeARangeLane()
    {
        var single = Item("single", "2026-11-12T05:00:00Z", "2026-11-13T05:00:00Z");
        Assert.False(ScheduleSpanLayout.IsMultiDay(single, Detroit));
        Assert.Empty(ScheduleSpanLayout.Build([single], new(2026, 11, 8), 7, Detroit));
    }

    [Fact]
    public void DenseWeekUsesStableNonOverlappingLanesAndKeepsEveryRange()
    {
        var source = Enumerable.Range(1, 8).Select(index => Item($"range-{index}",
            "2026-11-11T05:00:00Z", "2026-11-13T05:00:00Z")).ToList();
        source.Add(Item("adjacent", "2026-11-13T05:00:00Z", "2026-11-15T05:00:00Z"));
        var layouts = ScheduleSpanLayout.Build(source, new(2026, 11, 8), 7, Detroit);
        Assert.Equal(9, layouts.Count);
        Assert.Equal(source.Select(item => item.Id).Order(), layouts.Select(item => item.Occurrence.Id).Order());
        foreach (var lane in layouts.GroupBy(item => item.Lane))
        {
            var ordered = lane.OrderBy(item => item.Start).ToArray();
            for (var index = 1; index < ordered.Length; index++) Assert.True(ordered[index - 1].End <= ordered[index].Start);
        }
        Assert.Equal(0, layouts.Single(item => item.Occurrence.Id == "adjacent").Lane);
        Assert.Equal(layouts, ScheduleSpanLayout.Build(source.AsEnumerable().Reverse(), new(2026, 11, 8), 7, Detroit));
    }

    [Theory]
    [InlineData("2026-11-01T04:00:00Z", "2026-11-03T05:00:00Z", 0, 2)]
    [InlineData("2026-10-31T04:00:00Z", "2026-11-02T05:00:00Z", 0, 1)]
    [InlineData("2026-11-06T05:00:00Z", "2026-11-10T05:00:00Z", 5, 7)]
    public void WeekColumnsUseCivilDatesRatherThanElapsedTwentyFourHourDays(string from, string to, int start, int end)
    {
        var layout = Assert.Single(ScheduleSpanLayout.Build([Item("dst", from, to)], new(2026, 11, 1), 7, Detroit));
        Assert.Equal(start, layout.Start);
        Assert.Equal(end, layout.End);
    }

    [Fact]
    public void OvernightSpanKeepsBothDatesAndUsesProjectedOccurrenceRatherThanSeedDates()
    {
        var item = Item("overnight", "2026-11-12T04:00:00Z", "2026-11-12T06:00:00Z");
        item.TaskStartAt = DateTimeOffset.Parse("2026-10-01T00:00:00Z");
        item.TaskEndAt = DateTimeOffset.Parse("2026-10-02T00:00:00Z");
        var layout = Assert.Single(ScheduleSpanLayout.Build([item], new(2026, 11, 8), 7, Detroit));
        Assert.Equal(3, layout.Start);
        Assert.Equal(5, layout.End);
        Assert.Empty(ScheduleSpanLayout.Build([item], new(2026, 10, 1), 7, Detroit));
    }

    [Fact]
    public void AllDayRangeLeavesADeletedCivilDateEmpty()
    {
        // Samoa advanced from UTC-10 to UTC+14 at midnight. Pin the transition
        // because historical Windows and IANA timezone databases can differ.
        var midnight = new DateTime(1, 1, 1);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new(2011, 12, 30), new(2013, 1, 1), TimeSpan.Zero,
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(midnight, 1, 1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(midnight, 12, 31), TimeSpan.FromHours(24));
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test/Dateline", TimeSpan.FromHours(-10), "Dateline", "Before", "After", [rule]);
        var range = Item("dateline", "2011-12-29T10:00:00Z", "2011-12-31T10:00:00Z");
        var spans = ScheduleSpanLayout.Build([range], new(2011, 12, 25), 7, zone);
        Assert.Equal([(4, 5), (6, 7)], spans.Select(span => (span.Start, span.End)).ToArray());
        Assert.All(spans, span => Assert.Same(range, span.Occurrence));
        Assert.Empty(ScheduleSpanLayout.Build([range], new(2011, 12, 30), 1, zone));
    }

    private static ScheduleOccurrenceDto Item(string id, string from, string to) => new()
    {
        Id = id, Title = id, Kind = ScheduleOccurrenceKind.WorkBlock, IsAllDay = true,
        StartsAt = DateTimeOffset.Parse(from), EndsAt = DateTimeOffset.Parse(to)
    };
}
