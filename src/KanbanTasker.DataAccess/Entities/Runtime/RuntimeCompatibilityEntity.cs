namespace KanbanTasker.DataAccess.Entities;

/// <summary>Deployment-owned protocol envelope; runtime identities must not modify this row.</summary>
public sealed class RuntimeCompatibilityEntity
{
    public string Name { get; set; } = "kanban";
    public int MinimumApiProtocol { get; set; } = 3;
    public int MaximumApiProtocol { get; set; } = 3;
    public int MinimumWorkerProtocol { get; set; } = 2;
    public int MaximumWorkerProtocol { get; set; } = 2;
}
