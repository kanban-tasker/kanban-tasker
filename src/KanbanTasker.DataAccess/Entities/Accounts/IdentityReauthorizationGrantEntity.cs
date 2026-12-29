namespace KanbanTasker.DataAccess.Entities;

public sealed class IdentityReauthorizationGrantEntity
{
    public int Id { get; set; }
    public string HandleHash { get; set; } = string.Empty;
    public int UserProfileId { get; set; }
    public int InitiatingUserSessionId { get; set; }
    public int TargetUserIdentityId { get; set; }
    public int VerifiedUserIdentityId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }

    public UserProfileEntity? UserProfile { get; set; }
}
