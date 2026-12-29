namespace KanbanTasker.DataAccess.Entities;

public sealed class AccountSecurityEventEntity
{
    public long Id { get; set; }
    public int UserProfileId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string Result { get; set; } = string.Empty;
    public string Provider { get; set; } = string.Empty;
    public string ProviderEmail { get; set; } = string.Empty;
    public bool ProviderEmailVerified { get; set; }
    public int? UserIdentityId { get; set; }
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
    public string ClientKind { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string IpAddressHash { get; set; } = string.Empty;
    public string UserAgentHash { get; set; } = string.Empty;
    public string CorrelationId { get; set; } = string.Empty;
    public string MetadataJson { get; set; } = "{}";
}
