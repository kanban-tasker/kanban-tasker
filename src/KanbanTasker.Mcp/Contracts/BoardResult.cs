namespace KanbanTasker.Mcp.Contracts;

public sealed record BoardResult(int Id, int WorkspaceId, string Name, DateTimeOffset CreatedAt);

public sealed record BoardPageResult(IReadOnlyList<BoardResult> Items, string? NextCursor);

public sealed record BoardColumnResult(int Id, string Name, int Position);

public sealed record BoardDetailResult(int Id, int WorkspaceId, string Name, DateTimeOffset CreatedAt,
    IReadOnlyList<BoardColumnResult> Columns, string? NextCursor);
