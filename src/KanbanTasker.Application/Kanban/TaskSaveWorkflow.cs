using System.Diagnostics;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.Application.Notifications;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Kanban;

public sealed class TaskSaveWorkflow(
    IWorkspaceAccessService workspaceAccess,
    IWorkspaceKanbanService kanbanService,
    ITaskReminderWakeupScheduler reminderScheduler) : ITaskSaveWorkflow
{
    public Task<TaskSaveOutcome> SaveAsync(TaskDto task, CancellationToken cancellationToken = default)
    {
        return SaveCoreAsync(
            ct => workspaceAccess.GetDefaultWorkspaceAsync(ct),
            ct => kanbanService.SaveTaskAsync(task, ct),
            cancellationToken);
    }

    public Task<TaskSaveOutcome> SaveAsync(int workspaceId, TaskDto task, CancellationToken cancellationToken = default)
    {
        return SaveCoreAsync(
            ct => workspaceAccess.GetWorkspaceAsync(workspaceId, ct),
            ct => kanbanService.SaveTaskAsync(workspaceId, task, ct),
            cancellationToken);
    }

    private async Task<TaskSaveOutcome> SaveCoreAsync(
        Func<CancellationToken, Task<WorkspaceSession>> checkAccess,
        Func<CancellationToken, Task<TaskDto>> save,
        CancellationToken cancellationToken)
    {
        var outcome = await ExecuteSaveAsync(checkAccess, save, cancellationToken);

        return new TaskSaveOutcome(outcome.Result, outcome.AccessMilliseconds,
            outcome.SaveMilliseconds, outcome.ReminderRefreshMilliseconds);
    }

    internal async Task<DelegatedTaskWriteResult> SaveDelegatedAsync(
        DelegatedExecutionContext context,
        int workspaceId,
        DelegatedTaskCommand command,
        IDelegatedTaskMutations mutations,
        CancellationToken cancellationToken)
    {
        var outcome = await ExecuteSaveAsync(
            ct => workspaceAccess.GetWorkspaceAsync(workspaceId, ct),
            ct => mutations.SaveAsync(context, workspaceId, command, ct),
            cancellationToken);

        return outcome.Result;
    }

    private async Task<SaveExecution<T>> ExecuteSaveAsync<T>(
        Func<CancellationToken, Task<WorkspaceSession>> checkAccess,
        Func<CancellationToken, Task<T>> save,
        CancellationToken cancellationToken)
    {
        var phase = Stopwatch.StartNew();
        await checkAccess(cancellationToken);
        var accessMilliseconds = phase.ElapsedMilliseconds;

        phase.Restart();
        var saved = await save(cancellationToken);
        var saveMilliseconds = phase.ElapsedMilliseconds;

        // Save owns the durable task/reminder transaction. Only notify after it commits.
        phase.Restart();
        try
        {
            reminderScheduler.RequestRefresh();
        }
        catch (DelegatedCapacityException exception)
        {
            // The transaction already committed. A pre-execution throttle would be misleading.
            throw new InvalidOperationException("Reminder notification failed after commit.", exception);
        }

        return new SaveExecution<T>(saved, accessMilliseconds, saveMilliseconds, phase.ElapsedMilliseconds);
    }

    private sealed record SaveExecution<T>(T Result, long AccessMilliseconds, long SaveMilliseconds, long ReminderRefreshMilliseconds);
}
