namespace KanbanTasker.Mcp.Contracts;

public sealed record WorkspaceResult(int Id, string Name);

public sealed record WorkspacePageResult(IReadOnlyList<WorkspaceResult> Items, string? NextCursor);
