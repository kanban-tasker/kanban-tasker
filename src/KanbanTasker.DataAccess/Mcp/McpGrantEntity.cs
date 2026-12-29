namespace KanbanTasker.DataAccess.Mcp;

public sealed class McpGrantEntity
{
    public string AuthorizationId { get; set; } = string.Empty;
    public int UserProfileId { get; set; }
    public string ClientId { get; set; } = string.Empty;
    public string Resource { get; set; } = string.Empty;
    public string[] Scopes { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset AbsoluteExpiresAt { get; set; }
    public DateTimeOffset InactivityExpiresAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid RecoveryEpoch { get; set; }
    public ICollection<McpGrantWorkspaceEntity> Workspaces { get; set; } = [];
}

public sealed class McpGrantWorkspaceEntity
{
    public string AuthorizationId { get; set; } = string.Empty;
    public int WorkspaceId { get; set; }
    public McpGrantEntity? Grant { get; set; }
}
