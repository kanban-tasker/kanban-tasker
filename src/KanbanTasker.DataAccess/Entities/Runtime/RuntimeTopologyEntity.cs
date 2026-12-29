namespace KanbanTasker.DataAccess.Entities;

public sealed class RuntimeTopologyEntity
{
    public string Name { get; set; } = "kanban";
    public long Epoch { get; set; } = 1;
    public string Mode { get; set; } = "Single";
    public string? Deployment { get; set; }
    public string? ConfigurationHash { get; set; }
    public bool Draining { get; set; }
    public Guid? DrainToken { get; set; }
}

public sealed class RuntimeMembershipEntity
{
    public Guid ProcessId { get; set; }
    public long Epoch { get; set; }
    public DateTime LeaseExpiresAt { get; set; }
}
