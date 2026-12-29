namespace KanbanTasker.DataAccess.Entities;

public sealed class AppAnnouncementDismissalEntity
{
    public long Id { get; set; }
    public long AnnouncementId { get; set; }
    public int UserProfileId { get; set; }
    public DateTimeOffset DismissedAt { get; set; } = DateTimeOffset.UtcNow;

    public AppAnnouncementEntity? Announcement { get; set; }
    public UserProfileEntity? UserProfile { get; set; }
}
