namespace KanbanTasker.DataAccess.Entities;

public sealed class UserSessionEntity
{
    public int Id { get; set; }
    public int UserProfileId { get; set; }
    public int? UserIdentityId { get; set; }
    public string SessionKey { get; set; } = string.Empty;
    public string RefreshTokenHash { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string ClientKind { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastUsedAt { get; set; } = DateTimeOffset.UtcNow;

    public UserProfileEntity? UserProfile { get; set; }
    public UserIdentityEntity? UserIdentity { get; set; }
}
