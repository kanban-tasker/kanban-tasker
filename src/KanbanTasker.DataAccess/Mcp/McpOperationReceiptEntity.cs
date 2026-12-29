namespace KanbanTasker.DataAccess.Mcp;

public sealed class McpOperationReceiptEntity
{
    public int UserProfileId { get; set; }
    public string AuthorizationId { get; set; } = string.Empty;
    public int WorkspaceId { get; set; }
    public string Operation { get; set; } = string.Empty;
    public string OperationKey { get; set; } = string.Empty;
    public byte[] RequestHash { get; set; } = [];
    public int? TaskId { get; set; }
    public long? TaskVersion { get; set; }
    public DateTimeOffset CommittedAt { get; set; }
    public DateTimeOffset ResultExpiresAt { get; set; }
    public DateTimeOffset MarkerExpiresAt { get; set; }
}
