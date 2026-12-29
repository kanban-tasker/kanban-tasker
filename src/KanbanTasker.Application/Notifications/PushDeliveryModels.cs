namespace KanbanTasker.Application.Notifications;

public sealed record PushNotificationMessage(
    string Title,
    string Body,
    int WorkspaceId,
    int TaskId,
    string Route,
    long ReminderJobId,
    DateTime NotifyAt,
    DateTime ExpiresAt);

public enum PushDeliveryDisposition
{
    Attempted,
    Expired,
    // Reject this message without disabling the registration for future reminders.
    Rejected
}

public sealed record PushDeliveryResult(
    bool Succeeded,
    bool PermanentFailure,
    string ErrorCode = "",
    string ErrorMessage = "",
    PushDeliveryDisposition Disposition = PushDeliveryDisposition.Attempted,
    TimeSpan? RetryAfter = null);

public interface IPushDeliveryProvider
{
    string Provider { get; }
    Task<PushDeliveryResult> SendAsync(
        PushEndpointDeliveryTarget endpoint,
        PushNotificationMessage message,
        CancellationToken cancellationToken = default);
}

public sealed record PushEndpointDeliveryTarget(
    long Id,
    string Provider,
    string DeviceType,
    string DeviceId,
    string Address,
    string SubscriptionJson,
    int? UserProfileId = null,
    ApnsEnvironment? ApnsEnvironment = null);
