using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Fact]
    public void CompleteCollectionTaskRetainsChecklistTotalsWithoutInventingLoadedChildren()
    {
        var task = new PresentationTask(new TaskDto
        {
            Id = 77, BoardId = 7, Title = "Full task", Description = new string('d', 6000),
            CollectionStepCount = 12, CollectionCompletedStepCount = 9
        });
        Assert.True(task.HasCompleteDetails);
        Assert.Equal(12, task.SummaryStepCount);
        Assert.Equal(9, task.SummaryCompletedStepCount);
        Assert.Empty(task.Steps);
        Assert.Equal(6000, task.ToTaskDTO().Description.Length);
        var local = new PresentationTask(new TaskDto { Id = 1, BoardId = 7, Steps = [new() { Id = 2, TaskId = 1 }] });
        Assert.Null(local.SummaryStepCount);
        Assert.Single(local.Steps);
    }

    [Fact]
    public void TaskSummaryCannotOverwriteCompleteDescriptionOrRecurrence()
    {
        var task = TaskSummary();
        Assert.False(task.HasCompleteDetails);
        Assert.Equal("Truncated preview", task.DescriptionPreview);
        Assert.Empty(task.Description);
        Assert.Throws<InvalidOperationException>(() => task.ToTaskDTO());
        var due = new DateTimeOffset(2026, 9, 26, 12, 30, 45, TimeSpan.Zero);
        task.ApplyMetadata(new()
        {
            Id = 77, BoardId = 7, Description = new string('n', 6000), DueAt = due,
            RecurrenceKind = "Daily", RecurrenceTargetColumn = "Future", RecurrenceSourceTaskId = 12
        });
        var dto = task.ToTaskDTO();
        Assert.Equal(6000, dto.Description.Length);
        Assert.Equal(due, dto.DueAt);
        Assert.Equal("Future", dto.RecurrenceTargetColumn);
        Assert.Equal(12, dto.RecurrenceSourceTaskId);
    }

    [Fact]
    public void WrongTaskMetadataNeverMarksSummaryComplete()
    {
        var task = TaskSummary();
        Assert.Throws<InvalidOperationException>(() => task.ApplyMetadata(new() { Id = 77, BoardId = 999 }));
        Assert.False(task.HasCompleteDetails);
    }

    [Fact]
    public async Task TaskMetadataReadCoalescesAndRejectsChangedOwner()
    {
        var pending = new TaskCompletionSource<TaskMetadataDto>();
        var reads = 0;
        var reader = CreateProxy<ITaskAndBoardPages>(_ => { reads++; return pending.Task; });
        var model = SummaryModel();
        model.Board.Tasks.Add(TaskSummary());
        var current = true;
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => current, action => action());
        var first = model.EnsureCompleteTaskAsync(77);
        var second = model.EnsureCompleteTaskAsync(77);
        Assert.Equal(1, reads);
        current = false;
        pending.SetResult(new() { Id = 77, BoardId = 7, Description = "Full" });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        Assert.False(model.Board.Tasks.Single().HasCompleteDetails);
    }

    private static PresentationTask TaskSummary() => new(new TaskSummaryDto(
        77, 7, "Title", "Truncated preview", "Open", 1024, "High", "A,B", false, false,
        DateTimeOffset.UtcNow, null, null, null, null, null, null, 5, 2, 3,
        15, "Daily", "RegenerateOnComplete", 2, "Open", null, []));

    public interface ITaskAndBoardPages : IClientTaskPageReader, IClientBoardPageReader;
}
