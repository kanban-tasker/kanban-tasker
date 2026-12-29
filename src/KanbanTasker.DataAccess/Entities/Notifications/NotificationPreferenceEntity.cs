namespace KanbanTasker.DataAccess.Entities;

public sealed class NotificationPreferenceEntity
{
    public int UserProfileId { get; set; }
    public bool DueRemindersPushEnabled { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public UserProfileEntity? UserProfile { get; set; }
}
