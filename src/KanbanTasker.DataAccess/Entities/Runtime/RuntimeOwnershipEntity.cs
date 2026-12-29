namespace KanbanTasker.DataAccess.Entities;

public sealed class RuntimeOwnershipEntity
{
    public string Name { get; set; } = string.Empty;

    public Guid OwnerToken { get; set; }

    public DateTime LeaseExpiresAt { get; set; }
}
