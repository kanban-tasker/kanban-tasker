namespace KanbanTasker.Mcp.Authorization;

public static class McpToolPolicies
{
    public const string Read = "McpRead";
    public const string CreateTask = "McpCreateTask";
    public const string UpdateTask = "McpUpdateTask";
    public const string MoveTask = "McpMoveTask";
    public const string Recovery = "McpRecovery";
}
