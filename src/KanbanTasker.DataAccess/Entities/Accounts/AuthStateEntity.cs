namespace KanbanTasker.DataAccess.Entities;

public sealed class AuthStateEntity
{
    public int Id { get; set; }
    public string StateHash { get; set; } = string.Empty;
    public string Provider { get; set; } = string.Empty;
    public string Purpose { get; set; } = string.Empty;
    public string ReturnUrl { get; set; } = string.Empty;
    public string ClientKind { get; set; } = string.Empty;
    public bool? IsMcpLogin { get; set; }
    public string NonceHash { get; set; } = string.Empty;
    public int? UserProfileId { get; set; }
    public int? UserSessionId { get; set; }
    public int? TargetUserIdentityId { get; set; }
    public Guid? MicrosoftTodoConnectionGeneration { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ConsumedAt { get; set; }
}
