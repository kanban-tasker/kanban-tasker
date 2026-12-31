using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class TaskDatePresentationTests
{
    [Theory]
    [InlineData("Eastern Standard Time", 12, 31)]
    [InlineData("Eastern Standard Time", 3, 8)]
    [InlineData("Eastern Standard Time", 11, 1)]
    [InlineData("Tokyo Standard Time", 12, 31)]
    [InlineData("Line Islands Standard Time", 12, 31)]
    [InlineData("UTC", 12, 31)]
    public void PickerDisplaysTheFloatingDayInTheDeviceZone(string zoneId, int month, int day)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var due = new DateTimeOffset(2026, month, day, 0, 0, 0, TimeSpan.Zero);
        var projected = TaskDatePresentation.ForEditor(due.ToOffset(TimeSpan.FromHours(-5)), null, null, zone);
        var picker = TaskDatePresentation.PickerDate(projected, zone)!.Value;
        Assert.Equal(due.Date, TimeZoneInfo.ConvertTime(picker, zone).Date);
        Assert.Null(TaskDatePresentation.PickerDate(null, zone));
    }

    [Theory]
    [InlineData(2026, 3, 8, 2, 30, "does not exist")]
    [InlineData(2026, 11, 1, 1, 30, "occurs twice")]
    public void GapAndRepeatedCivilTimeCannotSilentlyChooseAnOffset(int year, int month, int day,
        int hour, int minute, string error)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        var civil = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        Assert.False(TaskDatePresentation.TryResolveLocalTime(civil, zone, out var result, out var message));
        Assert.Equal(default, result);
        Assert.Contains(error, message);
        Assert.Throws<ArgumentException>(() => TaskDatePresentation.FloatingDateWithTime(
            new(year, month, day, 0, 0, 0, TimeSpan.Zero), new(hour, minute, 0), zone));
    }

    [Theory]
    [InlineData(2026, 3, 8, 3, -4)]
    [InlineData(2026, 11, 1, 2, -5)]
    public void UnambiguousReplacementResolvesWithDateSpecificOffset(int year, int month, int day, int hour, int offset)
    {
        var civil = new DateTime(year, month, day, hour, 30, 0);
        Assert.True(TaskDatePresentation.TryResolveLocalTime(civil,
            TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"), out var result, out var error));
        Assert.Empty(error);
        Assert.Equal(TimeSpan.FromHours(offset), result.Offset);
        Assert.Equal(civil, result.DateTime);
    }

    [Theory]
    [InlineData("Eastern Standard Time", "2026-09-28T12:00:00Z", "Today", 17)]
    [InlineData("Eastern Standard Time", "2026-09-27T12:00:00Z", "Tomorrow", 17)]
    [InlineData("Eastern Standard Time", "2026-09-29T12:00:00Z", "Past due", 17)]
    [InlineData("Tokyo Standard Time", "2026-09-28T12:00:00Z", "Tomorrow", 6)]
    public void FriendlyTimedLabelAndClockUseTheSameLocalZone(string zone, string encodedNow, string label, int hour)
    {
        var due = DateTimeOffset.Parse("2026-09-28T21:00:00Z");
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(zone);
        var local = TimeZoneInfo.ConvertTime(due, timeZone);
        Assert.Equal(hour, local.Hour);
        Assert.Equal($"{label}, {local: h:mm tt}", TaskDatePresentation.FormatFriendlyInstant(due,
            DateTimeOffset.Parse(encodedNow), timeZone));
    }

    [Theory]
    [InlineData("2026-09-28T21:00:00Z")]
    [InlineData("2026-09-28T00:00:00Z")]
    public void CalendarAndTodayTaskRowsUseCanonicalLocalOrFloatingDisplay(string encoded)
    {
        var due = DateTimeOffset.Parse(encoded);
        var item = new TaskCalendarItem(new TaskDto { DueAt = due }, "Board");
        Assert.Equal(TaskDatePresentation.Format(due, null, null, "d", "g"), item.DueText);
        Assert.Equal(due, item.DueAt);
    }
    [Theory]
    [InlineData("2026-09-28T21:00:00Z", "Eastern Standard Time", 28, 17, -4)]
    [InlineData("2026-01-28T21:00:00Z", "Eastern Standard Time", 28, 16, -5)]
    [InlineData("2026-03-08T06:30:00Z", "Eastern Standard Time", 8, 1, -5)]
    [InlineData("2026-03-08T07:30:00Z", "Eastern Standard Time", 8, 3, -4)]
    [InlineData("2026-09-28T21:00:00Z", "Tokyo Standard Time", 29, 6, 9)]
    public void TimedInstantUsesSelectedZoneWithoutChangingInstant(string encoded, string zone, int day, int hour, int offset)
    {
        var due = DateTimeOffset.Parse(encoded);
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(zone);
        var shown = TaskDatePresentation.ForEditor(due, null, null, timeZone)!.Value;
        Assert.Equal(day, shown.Day);
        Assert.Equal(hour, shown.Hour);
        Assert.Equal(TimeSpan.FromHours(offset), shown.Offset);
        Assert.Equal(due, shown);
        Assert.Equal(shown.ToString("HH:mm"), TaskDatePresentation.TimeText(due, null, null, timeZone));
    }

    [Theory]
    [InlineData("Eastern Standard Time")]
    [InlineData("Tokyo Standard Time")]
    public void FloatingDateNeverShiftsAndHasNoInventedTime(string zone)
    {
        var due = new DateTimeOffset(2026, 9, 28, 0, 0, 0, TimeSpan.Zero);
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(zone);
        Assert.True(TaskDatePresentation.IsDateOnly(due, null, null));
        Assert.Equal(due, TaskDatePresentation.ForEditor(due, null, null, timeZone));
        Assert.Empty(TaskDatePresentation.TimeText(due, null, null, timeZone));
        Assert.Equal(due.ToString("d"), TaskDatePresentation.Format(due, null, null, "d", "g", timeZone));
        Assert.False(TaskDatePresentation.IsDateOnly(due, due.AddHours(-1), null));
        Assert.False(TaskDatePresentation.IsDateOnly(due, null, due.AddHours(1)));
    }

    [Theory]
    [InlineData("2026-09-28T21:00:00Z")]
    [InlineData("2026-09-28T00:00:00Z")]
    public void SummaryMetadataAndLegacyHydrationRoundTripCanonicalInstant(string encoded)
    {
        var due = DateTimeOffset.Parse(encoded);
        var metadata = new TaskMetadataDto { Id = 7, BoardId = 3, DueAt = due, Title = "Due task" };
        var mapped = EditableTaskMetadata.ToTask(metadata);
        var legacy = new PresentationTask(new TaskDto { Id = 7, BoardId = 3, DueAt = due, TimeDue = "09:00" });
        // Legacy display fields cannot override the authoritative canonical instant.
        Assert.Equal(due, legacy.ToTaskDTO().DueAt);
        var model = new PresentationTask(new TaskSummaryDto(7, 3, "Due task", "", "Open", 1, "None", "", false, false,
            null, null, null, due, null, null, null, 0, 0, 0, -1, "None", "RegenerateOnComplete", 1, "", null, []));
        Assert.Equal(due, model.DueAt);
        model.ApplyMetadata(metadata);
        Assert.Equal(due, model.ToTaskDTO().DueAt);
        Assert.Equal(mapped.TimeDue, model.TimeDue);
        Assert.Equal(mapped.DueDate, model.DueDate);
        Assert.Equal(mapped.TimeDue, legacy.TimeDue);
        Assert.Equal(TaskDatePresentation.ForEditor(due, null, null)!.Value.Offset, model.DueAt!.Value.Offset);
        var card = new KanbanTaskCard { DueAt = due };
        Assert.Equal(TaskDatePresentation.Format(due, null, null, "MMM d", "MMM d, h:mm tt"), card.DueText);
    }

    [Theory]
    [InlineData("Eastern Standard Time", -4)]
    [InlineData("Tokyo Standard Time", 9)]
    public void AddingTimeToFloatingDateUsesCivilDateZone(string zone, int offset)
    {
        var date = new DateTimeOffset(2026, 9, 28, 0, 0, 0, TimeSpan.Zero);
        var timed = TaskDatePresentation.FloatingDateWithTime(date, TimeSpan.FromHours(17), TimeZoneInfo.FindSystemTimeZoneById(zone));
        Assert.Equal(new DateTimeOffset(2026, 9, 28, 17, 0, 0, TimeSpan.FromHours(offset)), timed);
        Assert.Equal(TimeSpan.FromHours(offset), timed.Offset);
    }

    [Fact]
    public void EditorFloatingDateRemainsEncodedUntilUserAddsLocalTime()
    {
        var date = new DateTimeOffset(2026, 9, 28, 0, 0, 0, TimeSpan.Zero);
        var model = new PresentationTask(new TaskDto { DueAt = date });
        Assert.Empty(model.TimeDue);
        Assert.Equal(date, model.ToTaskDTO().DueAt);
        model.TimeDue = "17:00";
        var civil = new DateTime(2026, 9, 28, 17, 0, 0, DateTimeKind.Unspecified);
        Assert.Equal(new DateTimeOffset(civil, TimeZoneInfo.Local.GetUtcOffset(civil)), model.ToTaskDTO().DueAt);
    }
}
