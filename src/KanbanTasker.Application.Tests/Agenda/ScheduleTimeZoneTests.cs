using KanbanTasker.Application.Agenda;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using Xunit;

namespace KanbanTasker.Application.Tests.Agenda;

public sealed class ScheduleTimeZoneTests
{
    [Theory]
    [InlineData("America/Detroit", "2026-11-13T23:50-05:00", "2026-11-14T00:00-05:00", "2026-11-14T00:20-05:00")]
    [InlineData("Europe/Berlin", "2026-10-24T23:50+02:00", "2026-10-25T00:00+02:00", "2026-10-25T03:20+01:00")]
    [InlineData("Australia/Lord_Howe", "2026-10-03T23:50+10:30", "2026-10-04T00:00+10:30", "2026-10-04T02:40+11:00")]
    [InlineData("Asia/Kathmandu", "2026-11-13T23:50+05:45", "2026-11-14T00:00+05:45", "2026-11-14T00:20+05:45")]
    [InlineData("America/Santiago", "2026-09-05T23:50-04:00", "2026-09-06T01:00-03:00", "2026-09-06T01:20-03:00")]
    public void TimedOvernightWorkHasTheSameIntervalOnEitherSideOfTheDayBoundary(
        string zone, string start, string boundary, string end)
    {
        var task = new AgendaTaskDto { Id = 1, StartAt = Parse(start).ToUniversalTime(), EndAt = Parse(end).ToUniversalTime() };
        foreach (var (from, to) in new[] { (start, end), (start, boundary), (boundary, end) })
        {
            var item = Assert.Single(ScheduleOccurrenceBuilder.Build([task], Query(zone, from, to)).Occurrences);
            Assert.Equal(ScheduleOccurrenceKind.WorkBlock, item.Kind);
            Assert.False(item.IsAllDay);
            Assert.True(Parse(start).EqualsExact(item.StartsAt));
            Assert.True(Parse(end).EqualsExact(item.EndsAt));
        }
    }

    [Fact]
    public void TimedWorkEndingAtMidnightIsAbsentFromTheNextDay()
    {
        const string start = "2026-11-13T23:50-05:00", end = "2026-11-14T00:00-05:00";
        var task = new AgendaTaskDto { Id = 1, StartAt = Parse(start), EndAt = Parse(end) };
        var item = Assert.Single(ScheduleOccurrenceBuilder.Build([task], Query("America/Detroit", start, end)).Occurrences);
        Assert.False(item.IsAllDay);
        Assert.Equal(Parse(end), item.EndsAt);
        Assert.Empty(ScheduleOccurrenceBuilder.Build([task], Query("America/Detroit", end, "2026-11-15T00:00-05:00")).Occurrences);
    }

    [Fact]
    public void TimedRecurrenceRemainsTimedWhenAGapMovesItsStartToADayBoundary()
    {
        // Santiago skips midnight on September 6. On that date 01:00 is the
        // first valid instant, but this series was scheduled as a timed shift.
        var task = new AgendaTaskDto { Id = 1, StartAt = Parse("2026-09-04T01:00-04:00"),
            EndAt = Parse("2026-09-05T00:00-04:00"), RecurrenceKind = "Daily" };
        var items = ScheduleOccurrenceBuilder.Build([task], Query("America/Santiago",
            "2026-09-06T01:00-03:00", "2026-09-07T00:00-03:00")).Occurrences;
        var shift = Assert.Single(items);
        Assert.False(shift.IsAllDay);
        Assert.Equal(Parse("2026-09-06T01:00-03:00"), shift.StartsAt);
        Assert.Equal(Parse("2026-09-07T00:00-03:00"), shift.EndsAt);
    }

    [Theory]
    [InlineData("America/Detroit", "2026-11-01T00:00:00-04:00", "2026-12-01T00:00:00-05:00", "2026-11-12T05:00:00Z", "2026-11-13T05:00:00Z")]
    [InlineData("America/Los_Angeles", "2026-11-01T00:00:00-07:00", "2026-12-01T00:00:00-08:00", "2026-11-12T08:00:00Z", "2026-11-13T08:00:00Z")]
    [InlineData("Europe/Berlin", "2026-10-01T00:00:00+02:00", "2026-11-01T00:00:00+01:00", "2026-10-27T23:00:00Z", "2026-10-28T23:00:00Z")]
    [InlineData("Australia/Sydney", "2026-10-01T00:00:00+10:00", "2026-11-01T00:00:00+11:00", "2026-10-11T13:00:00Z", "2026-10-12T13:00:00Z")]
    [InlineData("Asia/Kathmandu", "2026-11-01T00:00:00+05:45", "2026-12-01T00:00:00+05:45", "2026-11-11T18:15:00Z", "2026-11-12T18:15:00Z")]
    [InlineData("UTC", "2026-11-01T00:00:00Z", "2026-12-01T00:00:00Z", "2026-11-12T00:00:00Z", "2026-11-13T00:00:00Z")]
    public void WorkBlock_UsesEachDatesZoneAndExclusiveEnd(string zone, string from, string to, string start, string end)
    {
        var task = new AgendaTaskDto { Id = 1217, StartAt = Parse(start), EndAt = Parse(end) };
        var result = ScheduleOccurrenceBuilder.Build([task], Query(zone, from, to));
        var occurrence = Assert.Single(result.Occurrences);
        Assert.True(occurrence.IsAllDay);
        Assert.Equal(Parse(start), occurrence.StartsAt);
        Assert.Equal(Parse(end), occurrence.EndsAt);
        Assert.Equal(Parse(start), occurrence.TaskStartAt);
        Assert.Equal(Parse(end), occurrence.TaskEndAt);
        Assert.Equal(Parse(start), task.StartAt);
        Assert.Equal(Parse(end), task.EndAt);
    }

    [Theory]
    [InlineData("2026-03-08T05:00:00Z", "2026-03-09T04:00:00Z", 23)]
    [InlineData("2026-11-01T04:00:00Z", "2026-11-02T05:00:00Z", 25)]
    public void TransitionDay_HasActualCivilDayLength(string start, string end, int hours)
    {
        var task = new AgendaTaskDto { Id = 1, StartAt = Parse(start), EndAt = Parse(end) };
        var occurrence = Assert.Single(ScheduleOccurrenceBuilder.Build([task], Query("America/Detroit", start, end)).Occurrences);
        Assert.True(occurrence.IsAllDay);
        Assert.Equal(Parse(start), occurrence.StartsAt);
        Assert.Equal(Parse(end), occurrence.EndsAt);
        Assert.Equal(hours, (occurrence.EndsAt - occurrence.StartsAt).TotalHours);
    }

    [Fact]
    public void RecurringDue_KeepsWallTimeAcrossSpringGapAndFallOverlap()
    {
        foreach (var (start, from, to, hour) in new[] {
            ("2026-03-07T02:30:00-05:00", "2026-03-07T00:00:00-05:00", "2026-03-10T00:00:00-04:00", 2),
            ("2026-10-31T01:30:00-04:00", "2026-10-31T00:00:00-04:00", "2026-11-03T00:00:00-05:00", 1) })
        {
            var task = new AgendaTaskDto { Id = 2, DueAt = Parse(start), RecurrenceKind = "Daily", RecurrenceInterval = 1 };
            var result = ScheduleOccurrenceBuilder.Build([task], Query("America/Detroit", from, to));
            Assert.Equal(3, result.Occurrences.Count);
            var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Detroit");
            Assert.Equal(hour, TimeZoneInfo.ConvertTime(result.Occurrences[2].StartsAt, zone).Hour);
            Assert.Equal(Parse(to).Offset, result.Occurrences[2].StartsAt.Offset);
        }
    }

    [Fact]
    public void DateOnlyDue_RetainsCivilDateAndUsesNextMidnightsOffset()
    {
        var task = new AgendaTaskDto { Id = 3, DueAt = Parse("2026-11-01T00:00:00Z") };
        var occurrence = Assert.Single(ScheduleOccurrenceBuilder.Build([task], Query("America/Detroit",
            "2026-11-01T00:00:00-04:00", "2026-11-03T00:00:00-05:00")).Occurrences);
        Assert.Equal(Parse("2026-11-01T04:00:00Z"), occurrence.StartsAt);
        Assert.Equal(Parse("2026-11-02T05:00:00Z"), occurrence.EndsAt);
    }

    [Theory]
    [InlineData("Australia/Lord_Howe", "2026-10-04T00:00:00+10:30", "2026-10-05T00:00:00+11:00", 23.5)]
    [InlineData("America/Santiago", "2026-09-06T01:00:00-03:00", "2026-09-07T00:00:00-03:00", 23)]
    public void CivilDay_HandlesHalfHourChangesAndMidnightGaps(string zone, string start, string end, double hours)
    {
        var task = new AgendaTaskDto { Id = 4, StartAt = Parse(start), EndAt = Parse(end) };
        var occurrence = Assert.Single(ScheduleOccurrenceBuilder.Build([task], Query(zone, start, end)).Occurrences);
        Assert.True(occurrence.IsAllDay);
        Assert.Equal(Parse(start), occurrence.StartsAt);
        Assert.Equal(Parse(end), occurrence.EndsAt);
        Assert.Equal(hours, (occurrence.EndsAt - occurrence.StartsAt).TotalHours);
    }

    [Fact]
    public void RecurringWorkBlock_KeepsExclusiveMidnightAfterDstAndPartialOverlap()
    {
        var task = new AgendaTaskDto { Id = 5, StartAt = Parse("2026-10-31T00:00:00-04:00"),
            EndAt = Parse("2026-11-01T00:00:00-04:00"), RecurrenceKind = "Daily", RecurrenceInterval = 1 };
        var result = ScheduleOccurrenceBuilder.Build([task], Query("America/Detroit",
            "2026-11-01T23:30:00-05:00", "2026-11-02T00:00:00-05:00"));
        var occurrence = Assert.Single(result.Occurrences);
        Assert.Equal(Parse("2026-11-02T05:00:00Z"), occurrence.EndsAt);
        Assert.Equal(Parse("2026-11-01T04:00:00Z"), occurrence.TaskStartAt);
    }

    [Fact]
    public void InvalidWorkInterval_KeepsExistingThirtyMinuteFallback()
    {
        var task = new AgendaTaskDto { Id = 6, StartAt = Parse("2026-11-12T15:00:00Z"), EndAt = Parse("2026-11-12T14:00:00Z") };
        foreach (var zone in new string?[] { null, "America/Detroit" })
        {
            var query = Query("UTC", "2026-11-12T00:00:00Z", "2026-11-13T00:00:00Z");
            query.TimeZoneId = zone;
            var occurrence = Assert.Single(ScheduleOccurrenceBuilder.Build([task], query).Occurrences);
            Assert.Equal(TimeSpan.FromMinutes(30), occurrence.EndsAt - occurrence.StartsAt);
        }
    }

    [Theory]
    [InlineData("2026-11-01T01:30:00-05:00", "2026-11-02T02:30:00-05:00", 60)]
    [InlineData("2026-11-01T01:15:00-05:00", "2026-11-02T02:15:00-05:00", 45)]
    public void RecurringWork_AnchoredInRepeatedHourRetainsPositiveDuration(string originalEnd, string expectedEnd, int minutes)
    {
        var task = new AgendaTaskDto { Id = 7, StartAt = Parse("2026-11-01T01:30:00-04:00"),
            EndAt = Parse(originalEnd), RecurrenceKind = "Daily", RecurrenceInterval = 1 };
        var occurrence = Assert.Single(ScheduleOccurrenceBuilder.Build([task], Query("America/Detroit",
            "2026-11-02T02:00:00-05:00", "2026-11-02T03:00:00-05:00")).Occurrences);
        Assert.Equal(Parse("2026-11-02T01:30:00-05:00"), occurrence.StartsAt);
        Assert.Equal(Parse(expectedEnd), occurrence.EndsAt);
        Assert.Equal(minutes, (occurrence.EndsAt - occurrence.StartsAt).TotalMinutes);
        Assert.Equal(occurrence.EndsAt, occurrence.TaskEndAt);
    }

    [Fact]
    public void RecurringWork_ResolvesEndAndDueIndependentlyOfShiftedGapStart()
    {
        var task = new AgendaTaskDto { Id = 8, StartAt = Parse("2026-09-04T00:00:00-04:00"),
            EndAt = Parse("2026-09-05T00:00:00-04:00"), DueAt = Parse("2026-09-04T12:00:00-04:00"),
            RecurrenceKind = "Daily", RecurrenceInterval = 1 };
        var result = ScheduleOccurrenceBuilder.Build([task], Query("America/Santiago",
            "2026-09-06T01:00:00-03:00", "2026-09-09T00:00:00-03:00"));
        Assert.Equal(3, result.Occurrences.Count);
        var first = result.Occurrences[0];
        Assert.Equal(Parse("2026-09-06T01:00:00-03:00"), first.StartsAt);
        Assert.Equal(Parse("2026-09-07T00:00:00-03:00"), first.EndsAt);
        Assert.Equal(first.EndsAt, first.TaskEndAt);
        Assert.Equal(Parse("2026-09-06T12:00:00-03:00"), first.TaskDueAt);
        Assert.Equal(Parse("2026-09-07T00:00:00-03:00"), result.Occurrences[1].StartsAt);
    }

    [Theory]
    [InlineData("Daily", "2026-09-07")]
    [InlineData("Weekly", "2026-09-13")]
    [InlineData("Monthly", "2026-10-06")]
    public void ExplicitOneAmAtSantiagoMidnightGapRetainsItsTime(string recurrence, string nextDate)
    {
        var oneAm = Parse("2026-09-06T04:00:00Z");
        AgendaTaskDto[] tasks = [
            new() { Id = 1, StartAt = oneAm, EndAt = oneAm.AddMinutes(30), RecurrenceKind = recurrence },
            new() { Id = 2, DueAt = oneAm, RecurrenceKind = recurrence },
            new() { Id = 3, StartAt = oneAm, RecurrenceKind = recurrence }
        ];
        var next = Parse($"{nextDate}T01:00:00-03:00");
        var query = Query("America/Santiago", "2026-09-06T01:00:00-03:00", $"{nextDate}T02:00:00-03:00");
        var items = ScheduleOccurrenceBuilder.Build(tasks, query).Occurrences;
        Assert.Equal(6, items.Count);
        foreach (var task in tasks)
        {
            var pair = items.Where(item => item.TaskId == task.Id).ToArray();
            Assert.Equal(new[] { oneAm, next }, pair.Select(item => item.StartsAt));
            Assert.All(pair, item =>
            {
                Assert.False(item.IsAllDay);
                Assert.Equal(item.StartsAt.AddMinutes(30), item.EndsAt);
            });
        }
    }

    [Theory]
    [InlineData("+05:30", 330)]
    [InlineData("GMT+05:30", 330)]
    [InlineData("-03:30", -210)]
    [InlineData("UTC-03:30", -210)]
    [InlineData("+14:00", 840)]
    [InlineData("-00:00", 0)]
    public void FixedOffsetIdProjectsInstantsAtTheRequestedOffset(string id, int minutes)
    {
        var instant = Parse("2026-11-12T12:00:00Z");
        var task = new AgendaTaskDto { Id = 1, StartAt = instant };
        var result = ScheduleOccurrenceBuilder.Build([task], Query(id, "2026-11-12T00:00Z", "2026-11-13T00:00Z"));
        var marker = Assert.Single(result.Occurrences);
        Assert.Equal(instant, marker.StartsAt);
        Assert.Equal(TimeSpan.FromMinutes(minutes), marker.StartsAt.Offset);
    }

    [Theory]
    [InlineData("+14:01")]
    [InlineData("-15:00")]
    [InlineData("+05:60")]
    [InlineData("+05:3x")]
    public void InvalidOffsetIdReturnsTheCalendarValidationError(string id)
    {
        var error = Assert.Throws<KanbanTasker.DataAccess.Repositories.Contracts.CollectionPageException>(() =>
            ScheduleOccurrenceBuilder.Build([], Query(id, "2026-11-12T00:00Z", "2026-11-13T00:00Z")));
        Assert.Equal("paging_request_invalid", error.Code);
    }

    [Fact]
    public void RecurringDateOnlyDue_SeededInMidnightGapRemainsAllDay()
    {
        var task = new AgendaTaskDto { Id = 9, DueAt = Parse("2026-09-06T00:00:00Z"),
            RecurrenceKind = "Daily", RecurrenceInterval = 1 };
        var occurrences = ScheduleOccurrenceBuilder.Build([task], Query("America/Santiago",
            "2026-09-06T01:00:00-03:00", "2026-09-09T00:00:00-03:00")).Occurrences;
        Assert.Equal(3, occurrences.Count);
        Assert.All(occurrences, item => Assert.True(item.IsAllDay));
        Assert.Equal(Parse("2026-09-06T01:00:00-03:00"), occurrences[0].StartsAt);
        Assert.Equal(Parse("2026-09-07T00:00:00-03:00"), occurrences[0].EndsAt);
        Assert.Equal(occurrences[0].EndsAt, occurrences[1].StartsAt);
        Assert.Equal(Parse("2026-09-08T00:00:00-03:00"), occurrences[1].EndsAt);
        Assert.Equal(occurrences[1].EndsAt, occurrences[2].StartsAt);
    }

    [Fact]
    public void RecurringAllDayWork_SeededInMidnightGapReturnsToCivilMidnight()
    {
        var task = new AgendaTaskDto { Id = 10, StartAt = Parse("2026-09-06T01:00:00-03:00"),
            EndAt = Parse("2026-09-07T00:00:00-03:00"), RecurrenceKind = "Daily", RecurrenceInterval = 1 };
        var occurrences = ScheduleOccurrenceBuilder.Build([task], Query("America/Santiago",
            "2026-09-07T00:00:00-03:00", "2026-09-09T00:00:00-03:00")).Occurrences;
        Assert.Equal(2, occurrences.Count);
        Assert.Equal(Parse("2026-09-07T00:00:00-03:00"), occurrences[0].StartsAt);
        Assert.Equal(Parse("2026-09-07T00:00:00-03:00"), occurrences[0].TaskStartAt);
        Assert.Equal(Parse("2026-09-08T00:00:00-03:00"), occurrences[0].TaskEndAt);
    }

    [Fact]
    public void RecurringWork_EndAndDueSeededInMidnightGapReturnToCivilMidnight()
    {
        var task = new AgendaTaskDto { Id = 11, StartAt = Parse("2026-09-05T00:00:00-04:00"),
            EndAt = Parse("2026-09-06T01:00:00-03:00"), DueAt = Parse("2026-09-06T01:00:00-03:00"),
            RecurrenceKind = "Daily", RecurrenceInterval = 1 };
        var occurrences = ScheduleOccurrenceBuilder.Build([task], Query("America/Santiago",
            "2026-09-06T01:00:00-03:00", "2026-09-09T00:00:00-03:00")).Occurrences;
        Assert.Equal(3, occurrences.Count);
        Assert.Equal(Parse("2026-09-07T00:00:00-03:00"), occurrences[0].EndsAt);
        Assert.Equal(occurrences[0].EndsAt, occurrences[0].TaskEndAt);
        Assert.Equal(occurrences[0].EndsAt, occurrences[0].TaskDueAt);
        Assert.Equal(Parse("2026-09-08T00:00:00-03:00"), occurrences[1].EndsAt);
    }

    [Theory]
    [InlineData("Daily")]
    [InlineData("Weekly")]
    public void Recurrence_SkippedCivilDateDoesNotShiftLaterDates(string recurrence)
    {
        var task = new AgendaTaskDto { Id = 12, DueAt = Parse("2011-12-23T00:00:00Z"),
            RecurrenceKind = recurrence, RecurrenceInterval = 1 };
        var occurrences = ScheduleOccurrenceBuilder.Build([task], Query("Pacific/Apia",
            "2011-12-23T00:00:00-10:00", "2012-01-14T00:00:00+14:00")).Occurrences;
        Assert.Contains(occurrences, item => item.StartsAt == Parse("2012-01-06T00:00:00+14:00"));
        Assert.Contains(occurrences, item => item.StartsAt == Parse("2012-01-13T00:00:00+14:00"));
        Assert.Equal(occurrences.Count, occurrences.Select(item => item.StartsAt).Distinct().Count());
        Assert.All(occurrences, item => Assert.True(item.IsAllDay));
        if (recurrence == "Weekly")
        {
            // Windows and IANA providers differ at the exact historical transition
            // instant. Neither may move the subsequent nominal Fridays to Saturday.
            var afterTransition = occurrences.Where(item => item.StartsAt >= Parse("2012-01-01T00:00:00+14:00")).ToArray();
            Assert.Equal(2, afterTransition.Length);
            Assert.All(afterTransition, item => Assert.Equal(DayOfWeek.Friday, item.StartsAt.DayOfWeek));
        }
    }

    [Fact]
    public void MonthlyRecurrence_SkippedDateRetainsOriginalDayOfMonth()
    {
        var task = new AgendaTaskDto { Id = 13, DueAt = Parse("2011-11-30T00:00:00Z"),
            RecurrenceKind = "Monthly", RecurrenceInterval = 1 };
        var occurrences = ScheduleOccurrenceBuilder.Build([task], Query("Pacific/Apia",
            "2011-11-01T00:00:00-10:00", "2012-02-01T00:00:00+14:00")).Occurrences;
        Assert.Contains(occurrences, item => item.StartsAt == Parse("2012-01-30T00:00:00+14:00"));
        Assert.DoesNotContain(occurrences, item => item.StartsAt.Date == new DateTime(2012, 1, 31));
    }

    [Fact]
    public void WeeklyWork_SkippedDateRetainsNominalStartEndAndDue()
    {
        var task = new AgendaTaskDto { Id = 14, StartAt = Parse("2011-12-23T00:00:00-10:00"),
            EndAt = Parse("2011-12-24T00:00:00-10:00"), DueAt = Parse("2011-12-23T12:00:00-10:00"),
            RecurrenceKind = "Weekly", RecurrenceInterval = 1 };
        var occurrences = ScheduleOccurrenceBuilder.Build([task], Query("Pacific/Apia",
            "2012-01-06T12:30:00+14:00", "2012-01-07T00:00:00+14:00")).Occurrences;
        var occurrence = Assert.Single(occurrences);
        Assert.Equal(Parse("2012-01-06T00:00:00+14:00"), occurrence.TaskStartAt);
        Assert.Equal(Parse("2012-01-07T00:00:00+14:00"), occurrence.TaskEndAt);
        Assert.Equal(Parse("2012-01-06T12:00:00+14:00"), occurrence.TaskDueAt);
    }

    [Fact]
    public void DateOnlyRecurrence_SeededOnSkippedDatePreservesNominalWeekday()
    {
        var task = new AgendaTaskDto { Id = 15, DueAt = Parse("2011-12-30T00:00:00Z"),
            RecurrenceKind = "Weekly", RecurrenceInterval = 1 };
        var occurrences = ScheduleOccurrenceBuilder.Build([task], Query("Pacific/Apia",
            "2012-01-01T00:00:00+14:00", "2012-01-15T00:00:00+14:00")).Occurrences;
        Assert.Equal(2, occurrences.Count);
        Assert.Equal(Parse("2012-01-06T00:00:00+14:00"), occurrences[0].StartsAt);
        Assert.Equal(Parse("2012-01-13T00:00:00+14:00"), occurrences[1].StartsAt);
    }

    [Fact]
    public void DateOnlyMonthlyRecurrence_SeededOnSkippedDatePreservesNominalDay()
    {
        var task = new AgendaTaskDto { Id = 16, DueAt = Parse("2011-12-30T00:00:00Z"),
            RecurrenceKind = "Monthly", RecurrenceInterval = 1 };
        var occurrences = ScheduleOccurrenceBuilder.Build([task], Query("Pacific/Apia",
            "2012-01-01T00:00:00+14:00", "2012-03-01T00:00:00+14:00")).Occurrences;
        Assert.Equal(2, occurrences.Count);
        Assert.Equal(Parse("2012-01-30T00:00:00+14:00"), occurrences[0].StartsAt);
        Assert.Equal(Parse("2012-02-29T00:00:00+14:00"), occurrences[1].StartsAt);
    }

    private static DateTimeOffset Parse(string value) => DateTimeOffset.Parse(value);
    private static AgendaQuery Query(string zone, string from, string to) => new()
    {
        WorkspaceId = 31, TimeZoneId = zone, From = Parse(from), To = Parse(to), DisplayMode = ScheduleDisplayMode.All
    };
}
