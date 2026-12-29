using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class TaskCalendarItemTests
{
    [Theory]
    [InlineData("", false)]
    [InlineData(" ", false)]
    [InlineData("None", false)]
    [InlineData("Unknown", false)]
    [InlineData("Low", true)]
    [InlineData("Medium", true)]
    [InlineData("High", true)]
    [InlineData("Critical", true)]
    public void PriorityBadgeIsOnlyVisibleForRecognizedPriorities(string priority, bool visible)
    {
        var item = new TaskCalendarItem(new TaskDto { ColorKey = priority }, "Board");

        Assert.Equal(visible, item.HasPriority);
    }

    [Fact]
    public void FloatingDueDate_UsesLocalCalendarDaysInEveryInstalledZone()
    {
        foreach (var zone in TimeZoneInfo.GetSystemTimeZones())
        foreach (var day in new[] { new DateTime(2026, 1, 15), new DateTime(2026, 7, 15) })
        {
            var due = new DateTimeOffset(day, TimeSpan.Zero);
            var item = new TaskCalendarItem(new TaskDto { DueAt = due.ToOffset(TimeSpan.FromHours(-5)) }, "Board");
            Assert.Equal(day, item.CalendarDate);
            var midnight = day.AddDays(1);
            var next = new DateTimeOffset(midnight, zone.GetUtcOffset(midnight));
            Assert.Equal(("Due tomorrow", false), item.GetDueStatus(next.AddDays(-2)));
            Assert.Equal(("Due today", false), item.GetDueStatus(next.AddTicks(-1)));
            Assert.Equal(("Overdue by 1 day", true), item.GetDueStatus(next));
            Assert.Equal(("Overdue by 2 days", true), item.GetDueStatus(next.AddDays(1)));
            Assert.Equal(due, item.DueAt);
        }
    }

    [Theory]
    [InlineData("America/Detroit", "2026-03-08", 23)]
    [InlineData("America/Detroit", "2026-11-01", 25)]
    [InlineData("Australia/Lord_Howe", "2026-10-04", 23.5)]
    [InlineData("Australia/Lord_Howe", "2026-04-05", 24.5)]
    public void FloatingDate_UsesNextLocalMidnightOnClockChanges(string zoneId, string date, double hours)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var due = DateTimeOffset.Parse(date + "T00:00:00Z");
        var start = TimeZoneInfo.ConvertTimeToUtc(due.Date, zone);
        var end = start.AddHours(hours);
        var item = new TaskCalendarItem(new TaskDto { DueAt = due }, "Board");
        DateTimeOffset Local(DateTime utc) => TimeZoneInfo.ConvertTime(new DateTimeOffset(utc), zone);
        Assert.Equal(("Due today", false), item.GetDueStatus(Local(start)));
        Assert.Equal(("Due today", false), item.GetDueStatus(Local(end.AddTicks(-1))));
        Assert.Equal(("Overdue by 1 day", true), item.GetDueStatus(Local(end)));
    }

    [Fact]
    public void MidnightWithWorkBlock_StillUsesExactTime()
    {
        var due = DateTimeOffset.Parse("2026-12-13T00:00:00Z");
        foreach (var task in new[] { new TaskDto { DueAt = due, StartAt = due.AddHours(-1) },
                                     new TaskDto { DueAt = due, EndAt = due.AddHours(1) } })
        {
            var item = new TaskCalendarItem(task, "Board");
            Assert.Equal(due.ToLocalTime().Date, item.CalendarDate);
            Assert.Equal(("Due in 5m", false), item.GetDueStatus(due.AddMinutes(-5)));
            Assert.Equal(("Due in less than a minute", false), item.GetDueStatus(due));
            Assert.Equal(("Overdue by 5m", true), item.GetDueStatus(due.AddMinutes(5)));
        }
    }

    [Fact]
    public void AllDayRow_UsesCalendarLabelsAndSuppressesInactiveDeadlines()
    {
        var task = new TaskDto { DueAt = new DateTimeOffset(DateTime.Today.Date.Ticks, TimeSpan.Zero) };
        var item = new TaskCalendarItem(task, "Board");
        Assert.False(item.IsOverdue);
        Assert.Equal("Due today", item.TimeRemaining);
        task.IsArchived = true;
        Assert.Equal((string.Empty, false), item.GetDueStatus(DateTimeOffset.Now.AddDays(1)));
        Assert.Equal("Archived", item.TimeRemaining);
    }

    [Fact]
    public void PastDueActiveTask_ShowsOverdueStatus()
    {
        var item = new TaskCalendarItem(new TaskDto { DueAt = DateTimeOffset.Now.AddDays(-1) }, "Board");
        Assert.True(item.IsOverdue);
        Assert.Equal("Overdue", item.TimeRemaining);
    }

    [Theory]
    [InlineData(true, false, false, "Completed")]
    [InlineData(false, true, false, "Archived")]
    [InlineData(false, false, true, "Archived")]
    public void InactiveTask_IsNotOverdue(bool completed, bool archived, bool archivedAt, string status)
    {
        var item = new TaskCalendarItem(new TaskDto
        {
            DueAt = DateTimeOffset.Now.AddDays(-1),
            FinishedAt = completed ? DateTimeOffset.Now : null,
            IsArchived = archived,
            ArchivedAt = archivedAt ? DateTimeOffset.Now : null
        }, "Board");
        Assert.False(item.IsOverdue);
        Assert.Equal(status, item.TimeRemaining);
    }

    [Fact]
    public void FutureAndUndatedTasks_AreNotOverdue()
    {
        Assert.False(new TaskCalendarItem(new TaskDto { DueAt = DateTimeOffset.Now.AddDays(1) }, "Board").IsOverdue);
        var undated = new TaskCalendarItem(new TaskDto(), "Board");
        Assert.False(undated.IsOverdue);
        Assert.Equal("No due time", undated.TimeRemaining);
    }

    [Fact]
    public void ClockRefresh_NotifiesTheBoundRow()
    {
        var item = new TaskCalendarItem(new TaskDto { DueAt = DateTimeOffset.Now.AddDays(-1) }, "Board");
        var changed = new List<string?>();
        item.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        item.UpdateTimeStatus();
        Assert.Contains(nameof(item.IsOverdue), changed);
        Assert.Contains(nameof(item.TimeRemaining), changed);
    }
}
