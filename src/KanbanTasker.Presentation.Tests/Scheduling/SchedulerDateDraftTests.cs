using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SchedulerProjectsRawLocalAndLegacyTimestampsWithoutChangingStoredValues(bool cloud)
    {
        var fixture = new TaskSchedulerPagingTests.Fixture();
        using var transport = new Handler(request => request.RequestUri!.AbsolutePath.Split('/').Last() switch
        {
            "capabilities" => Json(new PagingCapabilitiesDto(1, 50, 100, ["task-metadata", "configured-columns", "configured-column-anchors"])),
            "configured-columns" => Json(new PageDto<ConfiguredColumnDto>([], null, "v1", 0)),
            "selection" => Json(new ConfiguredColumnSelectionDto(null, "Open", "v1")),
            _ => Json(fixture.EditorTask!)
        });
        fixture.Owner.Cloud = cloud;
        var model = CreateSchedulerEditor(transport, fixture);
        var original = new DateTimeOffset(2026, 9, 29, 2, 30, 42, TimeSpan.FromHours(10)).AddTicks(1234);
        var local = TimeZoneInfo.ConvertTime(original, TimeZoneInfo.Local);
        fixture.EditorTask = new TaskDto
        {
            Id = 8, BoardId = 2, Title = "Raw transport timestamps",
            DueAt = original, StartAt = original, EndAt = original
        };
        await ((IAsyncRelayCommand)model.OpenOccurrenceCommand).ExecuteAsync(new ScheduleOccurrenceDto
            { TaskId = 8, BoardId = 2, WorkspaceId = 9 });

        Assert.Equal(local.Date, model.EditorDueDate!.Value.Date);
        Assert.Equal(local.Date, model.EditorStartDate!.Value.Date);
        Assert.Equal(local.Date, model.EditorEndDate!.Value.Date);
        Assert.Equal(new TimeSpan(local.Hour, local.Minute, 0), model.EditorDueTime);
        Assert.Equal(model.EditorDueTime, model.EditorStartTime);
        Assert.Equal(model.EditorDueTime, model.EditorEndTime);
        Assert.Equal(original, model.CurrentTask.DueAt);
        Assert.Equal(original.Offset, model.CurrentTask.DueAt!.Value.Offset);

        var floating = new DateTimeOffset(2026, 9, 29, 0, 0, 0, TimeSpan.Zero);
        fixture.EditorTask = new TaskDto { Id = 9, BoardId = 2, Title = "Floating day", DueAt = floating.ToOffset(TimeSpan.FromHours(10)) };
        await ((IAsyncRelayCommand)model.OpenOccurrenceCommand).ExecuteAsync(new ScheduleOccurrenceDto
            { TaskId = 9, BoardId = 2, WorkspaceId = 9 });
        Assert.True(model.IsDueAllDay);
        Assert.Equal(floating.Date, model.EditorDueDate!.Value.Date);
        Assert.Equal(floating.Date, model.EditorDueDate.Value.LocalDateTime.Date);
        Assert.Equal(TimeSpan.Zero, model.EditorDueTime);
        Assert.Null(model.EditorStartDate);
        Assert.Null(model.EditorEndDate);
        model.Deactivate();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SchedulerPickerDisplaysEasternDayAcrossSpringTransition(bool allDay)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        var due = new DateTimeOffset(2026, 3, 8, allDay ? 0 : 19, 0, 0, TimeSpan.Zero);
        var fixture = new TaskSchedulerPagingTests.Fixture();
        fixture.Owner.Cloud = false;
        fixture.EditorTask = new TaskDto { Id = 8, BoardId = 2, Title = "Spring", DueAt = due };
        using var transport = new Handler(_ => throw new InvalidOperationException());
        var model = CreateSchedulerEditor(transport, fixture, timeZoneProvider: () => zone);
        await ((IAsyncRelayCommand)model.OpenOccurrenceCommand).ExecuteAsync(new ScheduleOccurrenceDto
            { TaskId = 8, BoardId = 2, WorkspaceId = 9 });
        Assert.Equal(due.Date, TimeZoneInfo.ConvertTime(model.EditorDueDate!.Value, zone).Date);
        Assert.Equal(allDay, model.IsDueAllDay);
        Assert.Equal(TimeSpan.FromHours(allDay ? 0 : 15), model.EditorDueTime);
        Assert.Equal(due, model.CurrentTask.DueAt);
        model.Deactivate();
    }

    [Fact]
    public async Task SchedulerValidatesAllInputsBeforeMutationAndPreservesUntouchedTimestampPrecision()
    {
        var original = new DateTimeOffset(2026, 11, 1, 5, 30, 42, TimeSpan.Zero).AddTicks(1234);
        var writes = 0;
        using var transport = new Handler(request =>
        {
            if (request.Method == HttpMethod.Patch)
            {
                writes++;
                using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                Assert.Equal(original, body.RootElement.GetProperty("dueAt").GetDateTimeOffset());
                Assert.Equal(original.AddHours(-1), body.RootElement.GetProperty("startAt").GetDateTimeOffset());
                Assert.Equal(original.AddHours(1), body.RootElement.GetProperty("endAt").GetDateTimeOffset());
                return Json(new TaskDto { Id = 8, BoardId = 2 });
            }
            return request.RequestUri!.AbsolutePath.Split('/').Last() switch
            {
                "capabilities" => Json(new PagingCapabilitiesDto(1, 50, 100, ["task-metadata", "configured-columns", "configured-column-anchors"])),
                "metadata" => Json(new TaskMetadataDto { Id = 8, BoardId = 2, Title = "Task", DueAt = original,
                    StartAt = original.AddHours(-1), EndAt = original.AddHours(1) }),
                "selection" => Json(new ConfiguredColumnSelectionDto(null, "Open", "v1")),
                "configured-columns" => Json(new PageDto<ConfiguredColumnDto>([], null, "v1", 0)),
                _ => throw new InvalidOperationException(request.RequestUri.AbsolutePath)
            };
        });
        var model = CreateSchedulerEditor(transport, new());
        await ((IAsyncRelayCommand)model.OpenOccurrenceCommand).ExecuteAsync(new ScheduleOccurrenceDto
            { TaskId = 8, BoardId = 2, WorkspaceId = 9 });
        var dueTime = model.EditorDueTime;
        var endTime = model.EditorEndTime;
        Assert.Equal(0, dueTime.Seconds);
        model.EditorDueTime = TimeSpan.FromHours(12);
        model.EditorEndTime = TimeSpan.FromDays(1);
        await model.SaveTaskCommand.ExecuteAsync(null);
        Assert.Equal(0, writes);
        Assert.Equal(original, model.CurrentTask.DueAt);
        Assert.Equal(original.AddHours(1), model.CurrentTask.EndAt);
        Assert.True(model.IsEditorOpen);
        Assert.False(model.IsSaving);
        Assert.Contains("Choose a valid time", model.LoadErrorMessage);
        Assert.Equal(TimeSpan.FromDays(1), model.EditorEndTime);
        model.EditorDueTime = dueTime;
        model.EditorEndTime = endTime;
        model.CurrentTask.Title = "Only title changed";
        await model.SaveTaskCommand.ExecuteAsync(null);
        Assert.Equal(1, writes);
        model.Deactivate();
    }
}
