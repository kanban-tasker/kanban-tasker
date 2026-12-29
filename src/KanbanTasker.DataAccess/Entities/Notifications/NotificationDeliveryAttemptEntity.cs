namespace KanbanTasker.DataAccess.Entities;

public sealed class NotificationDeliveryAttemptEntity
{
    public long Id { get; set; }
    public long? TaskReminderJobId { get; set; }
    public long? PushEndpointId { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string Outcome { get; set; } = string.Empty;
    public string ErrorCode { get; set; } = string.Empty;
    public string ErrorMessage { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public TaskReminderJobEntity? TaskReminderJob { get; set; }
    public NotificationPushEndpointEntity? PushEndpoint { get; set; }
}
