namespace KanbanTasker.Shared.Dto;

/// <summary>A bounded model-context snapshot, not an editable board/task graph.</summary>
public sealed record AiWorkspaceContextDto(int WorkspaceId, string WorkspaceName, string Profile,
    string CollectionVersion, long ActiveTaskCount, IReadOnlyList<AiContextBoardDto> Boards,
    IReadOnlyList<AiContextTaskDto> Tasks)
{
    /// <summary>WinUI's latest authorized activity, independent of the task-card selection limit.</summary>
    public IReadOnlyList<TaskActivityEntryDto> ActivityEntries { get; init; } = [];
}

public sealed record AiContextBoardDto(int Id, string Name, IReadOnlyList<AiContextColumnDto> Columns);
public sealed record AiContextColumnDto(int Id, string ColumnName, int Position);
public sealed record AiContextTaskDto(int Id, int BoardId, string Title, string Category, string ColorKey,
    string Tags, long PositionKey, DateTimeOffset? DueAt, DateTimeOffset? StartAt, DateTimeOffset? EndAt,
    IReadOnlyList<TaskActivityEntryDto> ActivityEntries, IReadOnlyList<TaskStepPreviewDto> Steps);
