using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class PresentationTaskScheduleTests
{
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
