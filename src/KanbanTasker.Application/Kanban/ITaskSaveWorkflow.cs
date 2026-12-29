using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Kanban;

public interface ITaskSaveWorkflow
{
    Task<TaskSaveOutcome> SaveAsync(TaskDto task, CancellationToken cancellationToken = default);

    Task<TaskSaveOutcome> SaveAsync(int workspaceId, TaskDto task, CancellationToken cancellationToken = default);
}

public sealed record TaskSaveOutcome(
    TaskDto Task,
    long AccessMilliseconds,
    long SaveMilliseconds,
    long ReminderRefreshMilliseconds);
