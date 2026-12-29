namespace KanbanTasker.Mcp.Contracts;

/// <summary>Configured first-party navigation only; links are not access credentials.</summary>
public interface IMcpAppLinks
{
    string Task(int workspaceId, int taskId);
}
