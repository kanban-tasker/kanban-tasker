namespace KanbanTasker.DataAccess.Mcp;

/// <summary>Module-only storage reservations, maintained in each inserting/deleting transaction.</summary>
public sealed class McpStorageBudgetEntity
{
    public required string Name { get; set; }

    public long Used { get; set; }

    public long Maximum { get; set; }
}
