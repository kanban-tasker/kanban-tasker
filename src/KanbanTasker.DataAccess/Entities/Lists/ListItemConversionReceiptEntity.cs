namespace KanbanTasker.DataAccess.Entities;

/// <summary>Minimal replay evidence; source content and provider credentials are never stored.</summary>
public sealed class ListItemConversionReceiptEntity
{
    public int UserProfileId { get; set; }
    public Guid OperationId { get; set; }
    public string RequestHash { get; set; } = string.Empty;
    public int WorkspaceId { get; set; }
    public int ListId { get; set; }
    public int ItemId { get; set; }
    public int BoardId { get; set; }
    public int ColumnId { get; set; }
    public int TaskId { get; set; }
    // Cleared by the database on task deletion; recreating its numeric ID cannot restore this reference.
    public int? LiveTaskId { get; set; }
    public DateTime CompletedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
}
