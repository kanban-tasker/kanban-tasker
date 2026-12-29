namespace KanbanTasker.DataAccess.Entities;

public sealed class AppleDeletionReauthorizationGrantEntity
{
    public long Id { get; set; }
    public string HandleHash { get; set; } = string.Empty;
    public int UserProfileId { get; set; }
    public int UserSessionId { get; set; }
    public string ProtectedAuthorizationCode { get; set; } = string.Empty;
    public string AuthorizationCodeClient { get; set; } = "web";
    public string AppleIssuer { get; set; } = string.Empty;
    public string AppleSubject { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ConsumedAt { get; set; }

    public UserProfileEntity? UserProfile { get; set; }
}
