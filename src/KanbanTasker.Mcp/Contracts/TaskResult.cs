namespace KanbanTasker.Mcp.Contracts;

public sealed record TaskResult(int Id, int WorkspaceId, int BoardId, string Title, string? Description,
    string Column, DateTimeOffset? StartAt, DateTimeOffset? DueAt, DateTimeOffset? EndAt,
    DateTimeOffset? FinishedAt, int ReminderOffsetMinutes, bool IsRecurring, string Version, string AppUrl);

public sealed record TaskPageResult(IReadOnlyList<TaskResult> Items, string? NextCursor);
