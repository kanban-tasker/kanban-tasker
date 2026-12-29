using System.Globalization;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class ScheduleOccurrenceLabelTests
{
    private static readonly TimeZoneInfo Detroit = TimeZoneInfo.FindSystemTimeZoneById("America/Detroit");

    [Theory]
    [InlineData("2026-11-13T05:00Z")] // Day projection
    [InlineData("2026-11-14T05:00Z")] // Week projection
    public void OvernightWorkKeepsItsActualTimesEvenWhenTheProjectionIsClipped(string projectedEnd)
    {
        var work = Work("2026-11-12T05:00Z", projectedEnd);
        work.IsAllDay = true;
        work.TaskStartAt = DateTimeOffset.Parse("2026-11-13T04:00Z");
        work.TaskEndAt = DateTimeOffset.Parse("2026-11-13T06:00Z");
        Assert.Equal(new ScheduleOccurrenceLabel("Work Nov 12 11:00 PM-Nov 13 1:00 AM", IncludesDates: true), Label(work));
    }

    [Fact]
    public void FullCivilDayOnRollbackKeepsItsAllDayLabel()
    {
        var work = Work("2026-11-01T04:00Z", "2026-11-02T05:00Z");
        work.IsAllDay = true;
        work.TaskStartAt = work.StartsAt;
        work.TaskEndAt = work.EndsAt;
        Assert.Equal(new ScheduleOccurrenceLabel("Work all day"), Label(work));
    }

    [Theory]
    [InlineData("05:15", "05:45", "Work 1:15 AM -04:00-1:45 AM -04:00")]
    [InlineData("06:15", "06:45", "Work 1:15 AM -05:00-1:45 AM -05:00")]
    [InlineData("05:30", "06:00", "Work 1:30 AM -04:00-1:00 AM -05:00")]
    [InlineData("14:00", "15:00", "Work 9:00 AM-10:00 AM")]
    public void TimedWorkDistinguishesBothCopiesOfARepeatedHour(string from, string to, string expected)
    {
        Assert.Equal(expected, Label(Work($"2026-11-01T{from}Z", $"2026-11-01T{to}Z")).Text);
    }

    [Fact]
    public void AmbiguousDueMarkerShowsItsOwnOffset()
    {
        var marker = Work("2026-11-01T06:15Z", "2026-11-01T06:45Z");
        marker.Kind = ScheduleOccurrenceKind.Due;
        Assert.Equal("Due 1:15 AM -05:00", Label(marker).Text);
    }

    private static ScheduleOccurrenceLabel Label(ScheduleOccurrenceDto item) =>
        ScheduleOccurrenceLabel.Create(item, Detroit, CultureInfo.InvariantCulture);

    private static ScheduleOccurrenceDto Work(string from, string to) =>
        new() { Kind = ScheduleOccurrenceKind.WorkBlock, StartsAt = DateTimeOffset.Parse(from), EndsAt = DateTimeOffset.Parse(to) };
}
