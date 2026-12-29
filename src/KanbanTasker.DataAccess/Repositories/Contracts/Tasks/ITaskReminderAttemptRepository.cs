using KanbanTasker.DataAccess.Entities;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface ITaskReminderAttemptRepository
{
    Task<IReadOnlyList<long>> FindDueAsync(DateTime now, DateTime freshnessCutoff, int limit, CancellationToken cancellationToken);
    Task<TaskReminderJobEntity?> TryClaimAsync(long id, DateTime now, DateTime freshnessCutoff, int leaseSeconds, CancellationToken cancellationToken);
    Task<bool> RenewAsync(long id, string attemptToken, int leaseSeconds, CancellationToken cancellationToken);
    Task<bool> CanDeliverAsync(long id, string attemptToken, CancellationToken cancellationToken);
    Task<bool> RecordDeliveryAsync(long id, string attemptToken, ReminderDeliveryReceipt receipt, CancellationToken cancellationToken);
    Task<bool> TransitionAsync(long id, string attemptToken, ReminderAttemptTransition transition, CancellationToken cancellationToken);
}

public enum ReminderDeliveryOutcome
{
    Skipped,
    Delivered,
    TransientFailure,
    PermanentFailure,
    Expired,
    Rejected
}

public sealed record ReminderDeliveryReceipt(
    long? EndpointId,
    string Provider,
    string Address,
    string SubscriptionJson,
    ReminderDeliveryOutcome Outcome,
    string ErrorCode,
    string ErrorMessage,
    string? DeviceId = null,
    string? ApnsMetadataJson = null,
    DateTime? RetryNotBeforeUtc = null);

public enum ReminderAttemptDisposition
{
    Delivered,
    Canceled,
    Expired,
    Retry,
    Failed,
    Skipped
}

public sealed record ReminderAttemptTransition(
    ReminderAttemptDisposition Disposition,
    int AttemptCount = 0,
    DateTime? NextAttemptAt = null,
    string ErrorCode = "",
    string ErrorMessage = "");
