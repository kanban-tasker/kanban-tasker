namespace KanbanTasker.DataAccess.Entities;

public sealed class NotificationPushEndpointEntity
{
    public long Id { get; set; }
    public int UserProfileId { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string DeviceType { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string SubscriptionJson { get; set; } = string.Empty;
    public string UserAgent { get; set; } = string.Empty;
    public string MetadataJson { get; set; } = string.Empty;
    public string Status { get; set; } = "active";
    public int FailureCount { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastDeliveryAt { get; set; }
    public DateTime? LastFailureAt { get; set; }
    public string LastErrorCode { get; set; } = string.Empty;

    public UserProfileEntity? UserProfile { get; set; }
}
