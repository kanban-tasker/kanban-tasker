namespace KanbanTasker.Shared.Dto
{
    public class TaskNotificationDto
    {
        public int Id { get; set; }
        public int TaskId { get; set; }
        public DateTimeOffset NotifyAt { get; set; }
        public DateTimeOffset? DeliveredAt { get; set; }
        public string NotificationKey { get; set; } = string.Empty;
        public virtual TaskDto? Task { get; set; }
    }
}
