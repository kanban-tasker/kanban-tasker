namespace KanbanTasker.DataAccess.Entities;

public sealed class TaskNotificationEntity
{
    public int Id { get; set; }
    public int TaskId { get; set; }
    public DateTimeOffset NotifyAt { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }
    public string NotificationKey { get; set; } = string.Empty;

    public TaskEntity? Task { get; set; }
}
