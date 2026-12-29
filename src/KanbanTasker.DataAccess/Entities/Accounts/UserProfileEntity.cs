namespace KanbanTasker.DataAccess.Entities;

public sealed class UserProfileEntity
{
    public int Id { get; set; }
    public string Provider { get; set; } = "MicrosoftEntra";
    public string SubjectId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? BillingEmail { get; set; }
    public string? BillingDisplayName { get; set; }
    public DateTimeOffset? BillingEmailUpdatedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastSeenAt { get; set; } = DateTimeOffset.UtcNow;
    public string? SignupPlatform { get; set; }
    public string? LastSignInPlatform { get; set; }
    public string? LastActivePlatform { get; set; }
    public DateTimeOffset? StayedLocalAt { get; set; }
    public DateTimeOffset? DeletionRequestedAt { get; set; }

    public ICollection<WorkspaceMemberEntity> WorkspaceMemberships { get; set; } = [];
    public ICollection<UserIdentityEntity> Identities { get; set; } = [];
    public ICollection<UserSessionEntity> Sessions { get; set; } = [];
    public ICollection<MicrosoftTodoConnectionEntity> MicrosoftTodoConnections { get; set; } = [];
    public NotificationPreferenceEntity? NotificationPreference { get; set; }
    public ICollection<NotificationPushEndpointEntity> NotificationPushEndpoints { get; set; } = [];
    public ICollection<TaskReminderJobEntity> TaskReminderJobs { get; set; } = [];
}
