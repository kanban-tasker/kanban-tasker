using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class PresentationTaskScheduleTests
{
    [Fact]
    public void BoardPickerSeparatesTheCalendarDayFromTheStoredAllDayInstant()
    {
        var due = new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero);
        var task = new PresentationTask(new TaskDto { DueAt = due, TimeDue = "00:00" });
        // WinUI renders the picker value after converting it to the device zone.
        var displayed = task.PickerDueDate!.Value.ToLocalTime();
        Assert.Equal(due.Date, displayed.Date);
        Assert.Null(task.PickerDueTime);
        task.PickerDueDate = displayed;
        task.PickerDueTime = null;
        task.Title = "Only title changed";
        Assert.Equal(due, task.ToTaskDTO().DueAt);
        Assert.Empty(task.ToTaskDTO().TimeDue);

        task.PickerDueDate = displayed.AddDays(1);
        var saved = task.ToTaskDTO();
        Assert.Equal(due.AddDays(1), saved.DueAt);
        Assert.Equal(TimeSpan.Zero, saved.DueAt!.Value.Offset);
        Assert.Equal(due.AddDays(1).ToString("d"), saved.DueDate);
        Assert.Null(saved.StartAt);
        Assert.Null(saved.EndAt);
        var reopened = new PresentationTask(saved);
        Assert.Equal(due.AddDays(1).Date, reopened.PickerDueDate!.Value.LocalDateTime.Date);
        Assert.Null(reopened.PickerDueTime);
        reopened.PickerDueDate = null;
        Assert.Null(reopened.PickerDueDate);
        Assert.Null(reopened.ToTaskDTO().DueAt);
        Assert.Empty(reopened.ToTaskDTO().DueDate);
    }

    [Fact]
    public void BoardPickerPreservesTimedPrecisionAndExplicitTimeEdits()
    {
        var local = new DateTime(2026, 12, 31, 15, 40, 28).AddTicks(1234);
        var due = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        var task = new PresentationTask(new TaskDto { DueAt = due.ToUniversalTime() });
        Assert.Equal(local.Date, task.PickerDueDate!.Value.LocalDateTime.Date);
        Assert.Equal(new TimeSpan(15, 40, 0), task.PickerDueTime);
        task.PickerDueDate = task.PickerDueDate.Value.ToLocalTime();
        task.PickerDueTime = task.PickerDueTime;
        Assert.Equal(due, task.ToTaskDTO().DueAt);
        task.PickerDueDate = task.PickerDueDate.Value.AddDays(1);
        Assert.Equal(local.Date.AddDays(1).AddHours(15).AddMinutes(40), task.DueAt!.Value.LocalDateTime);
        task.PickerDueTime = null;
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), task.DueAt);
        task.PickerDueTime = new TimeSpan(9, 30, 0);
        Assert.Equal(new DateTime(2027, 1, 1, 9, 30, 0), task.DueAt!.Value.LocalDateTime);
    }

    [Fact]
    public void MetadataCanChangeTheMeaningOfMidnightWithoutChangingTheInstant()
    {
        var due = new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero);
        var task = new PresentationTask(new TaskDto { Id = 1, BoardId = 2, DueAt = due });
        task.ApplyMetadata(new TaskMetadataDto { Id = 1, BoardId = 2, DueAt = due, StartAt = due.AddHours(-2) });
        Assert.Equal(due.LocalDateTime.Date, task.PickerDueDate!.Value.LocalDateTime.Date);
        Assert.Equal(due.LocalDateTime.TimeOfDay, task.PickerDueTime);
        Assert.Equal(due, task.ToTaskDTO().DueAt);
        task.ApplyMetadata(new TaskMetadataDto { Id = 1, BoardId = 2, DueAt = due });
        Assert.Equal(due.Date, task.PickerDueDate!.Value.LocalDateTime.Date);
        Assert.Null(task.PickerDueTime);
    }

    [Fact]
    public void ChangingDueTime_UpdatesCanonicalDueAt()
    {
        var offset = TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 8, 20));
        var subject = new PresentationTask(new TaskDto
        {
            DueAt = new DateTimeOffset(2026, 8, 20, 23, 26, 0, offset),
            TimeDue = "23:26"
        });

        subject.TimeDue = "23:30";

        Assert.Equal(
            new DateTimeOffset(2026, 8, 20, 23, 30, 0, offset),
            subject.DueAt);
        Assert.Equal(subject.DueAt, subject.ToTaskDTO().DueAt);
    }

    [Fact]
    public void ChangingDueDate_PreservesSelectedDueTime()
    {
        var offset = TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 8, 20));
        var subject = new PresentationTask(new TaskDto
        {
            DueAt = new DateTimeOffset(2026, 8, 20, 23, 30, 0, offset),
            TimeDue = "23:30"
        });

        subject.DueAt = new DateTimeOffset(2026, 8, 21, 0, 0, 0, offset);

        Assert.Equal(
            new DateTimeOffset(2026, 8, 21, 23, 30, 0, offset),
            subject.DueAt);
    }

    [Theory]
    [InlineData("None", -1)]
    [InlineData("At Time of Due Date", 0)]
    [InlineData("5 Minutes Before", 5)]
    [InlineData("1 Hour Before", 60)]
    [InlineData("2 Days Before", 2880)]
    public void SelectingReminder_UpdatesCanonicalOffset(string reminder, int expectedOffset)
    {
        var subject = new PresentationTask(new TaskDto());

        subject.ReminderTime = reminder;

        Assert.Equal(expectedOffset, subject.ReminderOffsetMinutes);
        Assert.Equal(expectedOffset, subject.ToTaskDTO().ReminderOffsetMinutes);
    }

    [Fact]
    public void CanonicalReminderOffset_RestoresEditorSelectionWithoutLegacyLabel()
    {
        var subject = new PresentationTask(new TaskDto
        {
            ReminderTime = string.Empty,
            ReminderOffsetMinutes = 15
        });

        Assert.Equal("15 Minutes Before", subject.ReminderTime);
        Assert.Equal(15, subject.ReminderOffsetMinutes);
    }
}
