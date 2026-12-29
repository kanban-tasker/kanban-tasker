namespace KanbanTasker.DataAccess.Entities;

public sealed class MicrosoftTodoConnectionEntity
{
    public int Id { get; set; }
    public int UserProfileId { get; set; }
    public string Issuer { get; set; } = string.Empty;
    public string TenantId { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string ProtectedAccessToken { get; set; } = string.Empty;
    public string ProtectedRefreshToken { get; set; } = string.Empty;
    public DateTimeOffset AccessTokenExpiresAt { get; set; }
    public DateTimeOffset ConnectedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastRefreshAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }

    public Guid Generation { get; set; }
    // Retained after completion as the credential revision; a non-null lease
    // additionally identifies this marker as the active refresh attempt.
    public Guid RefreshAttempt { get; set; }
    public DateTime? RefreshLeaseExpiresAt { get; set; }

    public UserProfileEntity? UserProfile { get; set; }
}
