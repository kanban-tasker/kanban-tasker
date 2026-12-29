namespace KanbanTasker.Shared.Services;

public sealed class LocalCloudMigrationAnalysis
{
    public int WorkspaceCount { get; set; }
    public int BoardCount { get; set; }
    public int TaskCount { get; set; }
    public int ListCount { get; set; }
    public int ListItemCount { get; set; }
    public int AttachmentCount { get; set; }
}
