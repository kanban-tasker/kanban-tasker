using System.Diagnostics.Metrics;
using KanbanTasker.Application.Diagnostics;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Application.Notifications;

public sealed class TaskReminderJobService(
    TimeProvider timeProvider,
    IOptions<NotificationOptions>? options = null) : ITaskReminderJobService
{
    private static readonly Meter Meter = new(KanbanApplicationMeters.Name);
    private static readonly Counter<long> ReminderJobs = Meter.CreateCounter<long>("kanban_reminder_jobs_total");
    private readonly ReminderWorkerOptions _workerOptions = options?.Value.ReminderWorker ?? new ReminderWorkerOptions();

    public async Task RecalculateForTaskAsync(
        KanbanDbContext db,
        TaskEntity task,
        int userProfileId,
        int workspaceId,
        CancellationToken cancellationToken = default)
    {
        var canceledCount = await CancelScheduledForTaskAsync(db, task.Id, cancellationToken);
        if (canceledCount > 0)
        {
            ReminderJobs.Add(canceledCount, new KeyValuePair<string, object?>("status", "canceled"));
        }

        if (!ShouldSchedule(task))
        {
            return;
        }

        var now = timeProvider.GetUtcNow();
        var nowUtc = now.UtcDateTime;
        var dueAt = task.DueAt!.Value;
        var notifyAt = dueAt.AddMinutes(-Math.Max(0, task.ReminderOffsetMinutes));
        if (dueAt <= now)
        {
            return;
        }

        var scheduledAt = notifyAt <= now ? now : notifyAt;
        db.TaskReminderJobs.Add(new TaskReminderJobEntity
        {
            UserProfileId = userProfileId,
            WorkspaceId = workspaceId,
            TaskId = task.Id,
            DueAt = dueAt.UtcDateTime,
            NotifyAt = scheduledAt.UtcDateTime,
            ReminderOffsetMinutes = task.ReminderOffsetMinutes,
            Status = NotificationConstants.ReminderStatusScheduled,
            NextAttemptAt = scheduledAt.UtcDateTime,
            CreatedAt = nowUtc,
            UpdatedAt = nowUtc
        });
        ReminderJobs.Add(1, new KeyValuePair<string, object?>("status", "scheduled"));
    }

    public async Task CancelForTaskAsync(
        KanbanDbContext db,
        int taskId,
        CancellationToken cancellationToken = default)
    {
        var canceledCount = await CancelScheduledForTaskAsync(db, taskId, cancellationToken);
        if (canceledCount > 0)
        {
            ReminderJobs.Add(canceledCount, new KeyValuePair<string, object?>("status", "canceled"));
        }
    }

    public async Task<int> SuspendForWorkspaceAsync(
        KanbanDbContext db,
        int workspaceId,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var jobs = await db.TaskReminderJobs
            .Where(job => job.WorkspaceId == workspaceId &&
                          (job.Status == NotificationConstants.ReminderStatusScheduled ||
                           job.Status == NotificationConstants.ReminderStatusProcessing))
            .ToListAsync(cancellationToken);

        foreach (var job in jobs)
        {
            job.LockedBy = string.Empty;
            job.LockedUntil = null;
            job.UpdatedAt = now;
            if (job.Status == NotificationConstants.ReminderStatusProcessing)
            {
                job.Status = NotificationConstants.ReminderStatusCanceled;
                job.CanceledAt = now;
                job.LastErrorCode = NotificationConstants.ReminderErrorWorkspaceArchivedDuringProcessing;
                job.LastErrorMessage = "The workspace was archived while this reminder was being processed.";
                continue;
            }

            if (ReminderFreshnessPolicy.IsExpired(job.NotifyAt, now, _workerOptions))
            {
                Expire(job, now);
                continue;
            }

            job.Status = NotificationConstants.ReminderStatusSuspendedWorkspace;
            job.CanceledAt = null;
            job.LastErrorCode = NotificationConstants.ReminderErrorWorkspaceArchived;
            job.LastErrorMessage = "The reminder is suspended while its workspace is archived.";
        }

        return jobs.Count;
    }

    internal static void RecordCommittedArchive(int count)
    {
        if (count > 0)
            ReminderJobs.Add(count, new KeyValuePair<string, object?>("status", "workspace_archived"));
    }

    public async Task ResumeForWorkspaceAsync(
        KanbanDbContext db,
        int workspaceId,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var nowUtc = now.UtcDateTime;
        var jobs = await db.TaskReminderJobs
            .Include(job => job.Task)
                .ThenInclude(task => task!.Board)
            .Where(job => job.WorkspaceId == workspaceId &&
                          (job.Status == NotificationConstants.ReminderStatusSuspendedWorkspace ||
                           job.Status == NotificationConstants.ReminderStatusScheduled ||
                           job.Status == NotificationConstants.ReminderStatusProcessing))
            .ToListAsync(cancellationToken);

        foreach (var job in jobs)
        {
            job.LockedBy = string.Empty;
            job.LockedUntil = null;
            job.UpdatedAt = nowUtc;

            // A processing job may already have reached an external provider. Never replay it.
            if (job.Status == NotificationConstants.ReminderStatusProcessing)
            {
                Cancel(job, nowUtc, NotificationConstants.ReminderErrorWorkspaceArchivedDuringProcessing,
                    "The workspace was restored after this reminder entered processing; delivery outcome is unknown.");
                continue;
            }

            if (ReminderFreshnessPolicy.IsExpired(job.NotifyAt, nowUtc, _workerOptions))
            {
                Expire(job, nowUtc);
                continue;
            }

            var task = job.Task;
            var board = task?.Board;
            if (task is null || board is null || board.WorkspaceId != workspaceId ||
                task.IsArchived || task.ArchivedAt is not null || task.FinishedAt is not null ||
                task.ReminderOffsetMinutes < 0 || board.ArchivedAt is not null)
            {
                Cancel(job, nowUtc, NotificationConstants.ReminderErrorWorkspaceRestoreIneligible,
                    "The reminder is no longer eligible after the workspace was restored.");
                continue;
            }

            if (task.DueAt is not { } dueAt || dueAt <= now)
            {
                Cancel(job, nowUtc, NotificationConstants.ReminderErrorWorkspaceRestoreExpired,
                    "The task due date passed while the workspace was archived.");
                continue;
            }

            job.Status = NotificationConstants.ReminderStatusScheduled;
            job.DueAt = dueAt.UtcDateTime;
            job.ReminderOffsetMinutes = task.ReminderOffsetMinutes;
            // A quick archive/restore must not override a provider's retry deadline.
            var earliest = job.NotifyAt > nowUtc ? job.NotifyAt : nowUtc;
            if (job.NextAttemptAt < earliest) job.NextAttemptAt = earliest;
            job.CanceledAt = null;
            job.LastErrorCode = string.Empty;
            job.LastErrorMessage = string.Empty;
        }

        if (jobs.Count > 0)
        {
            ReminderJobs.Add(jobs.Count, new KeyValuePair<string, object?>("status", "workspace_restored"));
        }
    }

    private static bool ShouldSchedule(TaskEntity task) =>
        task.Id > 0 &&
        task.DueAt is not null &&
        task.ReminderOffsetMinutes >= 0 &&
        !task.IsArchived &&
        task.ArchivedAt is null &&
        task.FinishedAt is null;

    private async Task<int> CancelScheduledForTaskAsync(
        KanbanDbContext db,
        int taskId,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var existing = await db.TaskReminderJobs
            .Where(job => job.TaskId == taskId &&
                          (job.Status == NotificationConstants.ReminderStatusScheduled ||
                           job.Status == NotificationConstants.ReminderStatusProcessing))
            .ToListAsync(cancellationToken);

        foreach (var job in existing)
        {
            job.Status = NotificationConstants.ReminderStatusCanceled;
            job.CanceledAt = now;
            job.UpdatedAt = now;
            job.LockedUntil = null;
            job.LockedBy = string.Empty;
        }

        return existing.Count;
    }

    private static void Cancel(TaskReminderJobEntity job, DateTime now, string code, string message)
    {
        job.Status = NotificationConstants.ReminderStatusCanceled;
        job.CanceledAt = now;
        job.LastErrorCode = code;
        job.LastErrorMessage = message;
    }

    private static void Expire(TaskReminderJobEntity job, DateTime now)
    {
        job.Status = NotificationConstants.ReminderStatusExpired;
        job.CanceledAt = now;
        job.LastErrorCode = NotificationConstants.ReminderErrorDeliveryExpired;
        job.LastErrorMessage = "The reminder delivery window expired.";
    }
}
