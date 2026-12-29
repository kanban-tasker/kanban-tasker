namespace KanbanTasker.DataAccess.Repositories.Contracts;

public enum WorkerSweep
{
    AttachmentUploads,
    FeedbackScreenshots,
    FeedbackSupportEmails,
    WorkspaceRetention,
    CalendarProjectionRetention,
    SharedStateRetention
}

public sealed record WorkerSweepAttempt(WorkerSweep Sweep, Guid OccurrenceId, Guid AttemptToken);

/// <summary>Durable scheduled discovery; individual effects retain their own row-level protection.</summary>
public interface IWorkerScheduleRepository
{
    Task<WorkerSweepAttempt?> TryClaimAsync(WorkerSweep sweep, CancellationToken cancellationToken);

    Task<bool> RenewAsync(WorkerSweepAttempt attempt, CancellationToken cancellationToken);

    Task<bool> CompleteAsync(WorkerSweepAttempt attempt, TimeSpan interval, CancellationToken cancellationToken);

    Task<bool> DeferAsync(WorkerSweepAttempt attempt, TimeSpan delay, CancellationToken cancellationToken);
}
