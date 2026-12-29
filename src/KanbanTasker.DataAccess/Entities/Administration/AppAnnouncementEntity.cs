namespace KanbanTasker.DataAccess.Entities;

public sealed class AppAnnouncementEntity
{
    public long Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string Severity { get; set; } = "info";
    public string Placement { get; set; } = "banner";
    public string Audience { get; set; } = "all";
    public DateTimeOffset StartsAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? EndsAt { get; set; }
    public bool Dismissible { get; set; } = true;
    public string? ActionText { get; set; }
    public string? ActionUrl { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
    public int? CreatedByUserProfileId { get; set; }

    public UserProfileEntity? CreatedByUserProfile { get; set; }
    public ICollection<AppAnnouncementDismissalEntity> Dismissals { get; set; } = [];
}
