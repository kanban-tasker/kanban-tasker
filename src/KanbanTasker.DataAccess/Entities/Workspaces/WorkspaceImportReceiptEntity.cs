namespace KanbanTasker.DataAccess.Entities;

public sealed class WorkspaceImportReceiptEntity
{
    public int UserProfileId { get; set; }
    public Guid OperationId { get; set; }
    public string RequestHash { get; set; } = string.Empty;
    public int WorkspaceId { get; set; }
    public string ResultJson { get; set; } = string.Empty;
    public DateTimeOffset CompletedAt { get; set; }
}
