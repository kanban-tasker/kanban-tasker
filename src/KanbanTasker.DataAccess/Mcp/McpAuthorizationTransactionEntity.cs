namespace KanbanTasker.DataAccess.Mcp;

/// <summary>
/// A short-lived consent transaction. Handles and browser/session bindings are hashed;
/// the validated protocol request is protected by the host's module-specific protector.
/// </summary>
public sealed class McpAuthorizationTransactionEntity
{
    public string HandleHash { get; set; } = string.Empty;
    public string BrowserBindingHash { get; set; } = string.Empty;
    public string ProtectedRequest { get; set; } = string.Empty;
    public Guid RecoveryEpoch { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public int? UserProfileId { get; set; }
    public string? SessionBindingHash { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
}
