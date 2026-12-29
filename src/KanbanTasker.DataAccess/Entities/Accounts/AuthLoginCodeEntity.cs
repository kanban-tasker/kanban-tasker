namespace KanbanTasker.DataAccess.Entities;

public sealed class AuthLoginCodeEntity
{
    public int Id { get; set; }
    public int UserProfileId { get; set; }
    public int? UserIdentityId { get; set; }
    public string CodeHash { get; set; } = string.Empty;
    public string ClientKind { get; set; } = string.Empty;
    public bool? IsMcpLogin { get; set; }
    public string DeviceName { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ConsumedAt { get; set; }

    public UserProfileEntity? UserProfile { get; set; }
    public UserIdentityEntity? UserIdentity { get; set; }
}
