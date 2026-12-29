using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Enums;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class ScheduleVisibleRangeTests
{
    [Theory]
    [InlineData("America/Detroit", 2026, 3, 8, 23)]
    [InlineData("America/Detroit", 2026, 11, 1, 25)]
    [InlineData("Europe/Berlin", 2026, 3, 29, 23)]
    [InlineData("Europe/Berlin", 2026, 10, 25, 25)]
    [InlineData("Australia/Lord_Howe", 2026, 10, 4, 23.5)]
    [InlineData("Asia/Kathmandu", 2026, 11, 1, 24)]
    public void DayUsesOffsetsAtBothBoundaries(string id, int year, int month, int day, double hours)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(id);
        var (from, to) = ScheduleVisibleRange.For(new(year, month, day), ScheduleViewMode.Day, zone);
        Assert.Equal(hours, (to - from).TotalHours);
        Assert.Equal(TimeSpan.Zero, from.TimeOfDay);
        Assert.Equal(TimeSpan.Zero, to.TimeOfDay);
    }

    [Fact]
    public void MonthDaySelectionUsesTheZoneAtActivation()
    {
        var west = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
        var displayedDay = ScheduleVisibleRange.Days(new(2026, 11, 12), ScheduleViewMode.Month)
            .Single(day => day.Month == 11 && day.Day == 12);

        var selected = ScheduleVisibleRange.StartOfDay(displayedDay, west);

        Assert.Equal(new DateTimeOffset(2026, 11, 12, 8, 0, 0, TimeSpan.Zero), selected.ToUniversalTime());
        Assert.Equal(TimeSpan.FromHours(-8), selected.Offset);
    }

    [Fact]
    public void NovemberMonthDoesNotCarryStandardOffsetBackAcrossDst()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Detroit");
        var (from, to) = ScheduleVisibleRange.For(new(2026, 11, 12), ScheduleViewMode.Month, zone);
        Assert.Equal(DateTimeOffset.Parse("2026-11-01T00:00:00-04:00"), from);
        Assert.Equal(DateTimeOffset.Parse("2026-12-13T00:00:00-05:00"), to);
    }

    [Theory]
    [InlineData("America/Sao_Paulo", 2018, 11, 4, 1)]
    public void MidnightClockChangesUseFirstExistingInstant(string id, int year, int month, int day, int hour)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(id);
        var (from, to) = ScheduleVisibleRange.For(new(year, month, day), ScheduleViewMode.Day, zone);
        Assert.False(zone.IsInvalidTime(from.DateTime));
        Assert.Equal(hour, from.Hour);
        Assert.True(to >= from);
    }

    [Fact]
    public void MidnightGapAndOverlapUseFirstRealInstant()
    {
        var midnight = new DateTime(1, 1, 1);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new(2026, 1, 1), new(2026, 12, 31),
            TimeSpan.FromHours(1), TimeZoneInfo.TransitionTime.CreateFixedDateRule(midnight, 3, 8),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(midnight.AddHours(1), 11, 1));
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test/Midnight", TimeSpan.Zero, "Midnight", "Standard", "Summer", [rule]);
        var spring = ScheduleVisibleRange.For(new(2026, 3, 8), ScheduleViewMode.Day, zone);
        Assert.Equal(1, spring.From.Hour);
        Assert.Equal(23, (spring.To - spring.From).TotalHours);
        var autumn = ScheduleVisibleRange.For(new(2026, 11, 1), ScheduleViewMode.Day, zone);
        Assert.Equal(TimeSpan.FromHours(1), autumn.From.Offset);
        Assert.Equal(25, (autumn.To - autumn.From).TotalHours);
    }
}
