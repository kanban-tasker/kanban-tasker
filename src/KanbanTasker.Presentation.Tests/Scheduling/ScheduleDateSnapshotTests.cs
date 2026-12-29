using KanbanTasker.Presentation.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class ScheduleDateSnapshotTests
{
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");

    [Fact]
    public void UnchangedRepeatedTimeRetainsOriginalOffsetAndSubminutePrecision()
    {
        var original = new DateTimeOffset(2026, 11, 1, 1, 30, 42, TimeSpan.FromHours(-4)).AddTicks(1234);
        var date = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.FromHours(-4));
        var snapshot = new ScheduleDateSnapshot(original, date, new(1, 30, 0));
        var unchanged = snapshot.Resolve(date, new(1, 30, 0), timeZone: Eastern)!.Value;
        Assert.Equal(original, unchanged);
        Assert.Equal(original.Offset, unchanged.Offset);
        Assert.Equal(original.Ticks, unchanged.Ticks);
        Assert.Throws<ArgumentException>(() => snapshot.Resolve(date, new(1, 45, 0), timeZone: Eastern));
        Assert.Null(snapshot.Resolve(null, new(1, 45, 0), timeZone: Eastern));
    }

    [Theory]
    [InlineData(2026, 3, 8, 2, 30)]
    [InlineData(2026, 11, 1, 1, 30)]
    public void NewCivilInputRejectsGapAndRepeatedTime(int year, int month, int day, int hour, int minute)
    {
        var date = new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.Zero);
        var snapshot = new ScheduleDateSnapshot(null, null, default);
        Assert.Throws<ArgumentException>(() => snapshot.Resolve(date, new(hour, minute, 0), timeZone: Eastern));
        Assert.Throws<ArgumentException>(() => TaskDatePresentation.ResolveLocalDateAndTime(date, new(hour, minute, 0), Eastern));
    }

    [Fact]
    public void EditedCivilTimeUsesDateSpecificZoneNotCarriedPickerOffset()
    {
        var date = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.FromHours(-4));
        var result = TaskDatePresentation.ResolveLocalDateAndTime(date, new(2, 30, 0), Eastern)!.Value;
        Assert.Equal(TimeSpan.FromHours(-5), result.Offset);
        Assert.Equal(2, result.Hour);
        Assert.Throws<ArgumentException>(() => TaskDatePresentation.ResolveLocalDateAndTime(date, TimeSpan.FromDays(1), Eastern));
        Assert.Null(TaskDatePresentation.ResolveLocalDateAndTime(null, TimeSpan.FromHours(9), Eastern));
    }

    [Fact]
    public void FloatingDateDoesNotApplyTimezoneOrRejectDaylightSavingBoundary()
    {
        var date = new DateTimeOffset(2026, 3, 8, 0, 0, 0, TimeSpan.FromHours(9));
        var snapshot = new ScheduleDateSnapshot(null, null, default);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 0, 0, 0, TimeSpan.Zero),
            snapshot.Resolve(date, new(2, 30, 0), allDay: true, timeZone: Eastern));
    }
}
