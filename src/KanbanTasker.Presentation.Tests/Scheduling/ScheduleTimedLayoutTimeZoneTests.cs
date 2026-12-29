using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.WinUI.Controls.Scheduler;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class ScheduleTimedLayoutTimeZoneTests
{
    [Theory]
    [InlineData("America/Detroit", "2026-03-08T13:00:00Z")]
    [InlineData("America/Detroit", "2026-11-01T14:00:00Z")]
    [InlineData("Europe/Berlin", "2026-03-29T07:00:00Z")]
    [InlineData("Australia/Lord_Howe", "2026-10-03T22:00:00Z")]
    [InlineData("Asia/Kathmandu", "2026-11-01T03:15:00Z")]
    [InlineData("America/Santiago", "2026-09-06T12:00:00Z")]
    public void NineOClockRemainsOnNineOClockGridLineAcrossOffsetChanges(string id, string start)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(id);
        var instant = DateTimeOffset.Parse(start);
        var item = Display(instant, instant.AddHours(1), zone);
        var visual = Assert.Single(ScheduleLayoutCalculator.BuildTimedLayout([item], DateOnly.FromDateTime(item.StartsAt.Date), timeZone: zone));
        Assert.Equal(9 * ScheduleLayoutCalculator.HourHeight, visual.Top);
        Assert.Equal(9 * ScheduleLayoutCalculator.HourHeight + 2, visual.DisplayTop);
        Assert.Equal(ScheduleLayoutCalculator.HourHeight, visual.Height);
    }

    [Theory]
    [InlineData("2026-11-02T04:30:00Z", 2026, 11, 1, true)]
    [InlineData("2026-11-02T05:00:00Z", 2026, 11, 1, false)]
    [InlineData("2026-03-09T04:30:00Z", 2026, 3, 8, false)]
    public void DayMembershipUsesActualMidnightRatherThanFixedTwentyFourHours(string start, int year, int month, int day, bool included)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Detroit");
        var instant = DateTimeOffset.Parse(start);
        var item = Display(instant, instant.AddMinutes(15), zone);
        var boundary = new DateOnly(year, month, day);
        var layout = ScheduleLayoutCalculator.BuildTimedLayout([item], boundary, timeZone: zone);
        Assert.Equal(included ? 1 : 0, layout.Count);
    }

    [Theory]
    [InlineData("America/Detroit", "2026-11-01T05:15Z", "2026-11-01T06:15Z")]
    [InlineData("Australia/Lord_Howe", "2026-04-04T14:40Z", "2026-04-04T15:10Z")]
    public void BothOccurrencesOfRepeatedTimeHaveSeparateHitTargets(string zoneId, string first, string second)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var starts = new[] { DateTimeOffset.Parse(first), DateTimeOffset.Parse(second) };
        var items = starts.Select(time => Display(time, time.AddMinutes(10), zone)).ToArray();
        items[1].Id = "second";
        var layout = ScheduleLayoutCalculator.BuildTimedLayout(items.Reverse(), DateOnly.FromDateTime(items[0].StartsAt.Date), timeZone: zone);
        Assert.Equal(2, layout.Count);
        Assert.Equal(layout[0].DisplayTop, layout[1].DisplayTop);
        Assert.True(layout[0].LeftPercent + layout[0].WidthPercent <= layout[1].LeftPercent);
        Assert.Equal("timed", layout[0].Occurrence.Id);
    }

    [Fact]
    public void RollbackCoverageUsesBothClockSegmentsAndExcludesTheEndInstant()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Detroit");
        var date = new DateOnly(2026, 11, 1);
        var start = DateTimeOffset.Parse("2026-11-01T05:30Z");
        var block = Display(start, start.AddMinutes(30), zone);
        var overlap = Display(start.AddMinutes(5), start.AddMinutes(15), zone);
        overlap.Id = "overlap";
        var visuals = ScheduleLayoutCalculator.BuildTimedLayout([block, overlap], date, timeZone: zone);
        var first = Assert.Single(visuals, v => v.Occurrence == block);
        Assert.Equal(32, first.Height);
        Assert.Equal(2, first.LaneCount);
        Assert.NotEqual(first.Lane, visuals.Single(v => v.Occurrence == overlap).Lane);

        block.EndsAt = start.AddMinutes(45);
        var split = ScheduleLayoutCalculator.BuildTimedLayout([block], date, timeZone: zone);
        Assert.Equal(new double[] { 64, 96 }, split.Select(v => v.Top));
        block.EndsAt = start.AddMinutes(65);
        var merged = Assert.Single(ScheduleLayoutCalculator.BuildTimedLayout([block], date, timeZone: zone));
        Assert.Equal(64, merged.Top);
        Assert.Equal(64, merged.Height);
    }

    [Theory]
    [InlineData("America/Detroit", "2026-11-01T05:45Z", 105, 60)]
    [InlineData("Europe/Berlin", "2026-10-25T00:45Z", 165, 120)]
    [InlineData("Australia/Lord_Howe", "2026-04-04T14:45Z", 105, 90)]
    public void RollbackAnchorsMarkersOnceAndSplitsOnlyWork(string zoneId, string instant, int markerMinute, int rollbackMinute)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var start = DateTimeOffset.Parse(instant);
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, zone).Date);
        foreach (var kind in new[] { ScheduleOccurrenceKind.Due, ScheduleOccurrenceKind.Start })
        {
            var marker = Display(start, start.AddMinutes(30), zone);
            marker.Kind = kind;
            var card = Assert.Single(ScheduleLayoutCalculator.BuildTimedLayout([marker], date, timeZone: zone));
            Assert.Equal(markerMinute * ScheduleLayoutCalculator.HourHeight / 60, card.Top);
        }

        // Twenty minutes crosses the rollback with disjoint clock segments in all three zones.
        var work = Display(start, start.AddMinutes(20), zone);
        var segments = ScheduleLayoutCalculator.BuildTimedLayout([work], date, timeZone: zone);
        Assert.Equal(new[] { rollbackMinute, markerMinute }.Select(m => m * ScheduleLayoutCalculator.HourHeight / 60),
            segments.Select(card => card.Top));
    }

    [Fact]
    public void SkippedDateKeepsItsMonthColumnAndHasNoEvents()
    {
        var zone = DatelineTestZone();
        var skipped = new DateOnly(2011, 12, 30);
        var days = ScheduleVisibleRange.Days(skipped, ScheduleViewMode.Month);
        Assert.Equal(42, days.Distinct().Count());
        Assert.Equal(skipped, days.Single(day => day == skipped));
        var (from, to) = ScheduleVisibleRange.For(skipped, ScheduleViewMode.Day, zone);
        Assert.Equal(from, to);
        var item = Display(from.AddMinutes(-30), to.AddMinutes(30), zone);
        Assert.Empty(ScheduleLayoutCalculator.BuildTimedLayout([item], skipped, timeZone: zone));
        Assert.Single(ScheduleLayoutCalculator.BuildTimedLayout([item], skipped.AddDays(1), timeZone: zone));
    }

    internal static TimeZoneInfo DatelineTestZone()
    {
        // Pin the -10 to +14 transition independently of the installed timezone database.
        var midnight = DateTime.MinValue;
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new(2011, 12, 30), new(2013, 12, 31),
            TimeSpan.Zero, TimeZoneInfo.TransitionTime.CreateFixedDateRule(midnight, 1, 1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(midnight.AddMilliseconds(1), 12, 31), TimeSpan.FromHours(24));
        return TimeZoneInfo.CreateCustomTimeZone("Test/Dateline", TimeSpan.FromHours(-10), "Dateline", "Old", "New", [rule]);
    }

    private static ScheduleOccurrenceDto Display(DateTimeOffset from, DateTimeOffset to, TimeZoneInfo zone) => new()
    {
        Id = "timed", Title = "Timed task", Kind = ScheduleOccurrenceKind.WorkBlock,
        StartsAt = TimeZoneInfo.ConvertTime(from, zone), EndsAt = TimeZoneInfo.ConvertTime(to, zone)
    };
}
