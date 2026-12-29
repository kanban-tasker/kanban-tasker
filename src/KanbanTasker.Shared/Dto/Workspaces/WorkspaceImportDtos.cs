namespace KanbanTasker.Shared.Dto;

public sealed class WorkspaceImportRequestDto
{
    public int SchemaVersion { get; set; } = 1;
    public WorkspaceDto Workspace { get; set; } = new();
    public IReadOnlyList<BoardDto> Boards { get; set; } = [];
    public IReadOnlyList<ColumnDto> Columns { get; set; } = [];
    public IReadOnlyList<TaskDto> Tasks { get; set; } = [];
    public IReadOnlyList<TaskStepDto> Steps { get; set; } = [];
    public IReadOnlyList<TaskActivityEntryDto> ActivityEntries { get; set; } = [];
    public IReadOnlyList<TaskNoteVersionDto> NoteVersions { get; set; } = [];
    public IReadOnlyList<TaskDependencyDto> Dependencies { get; set; } = [];
    public IReadOnlyList<TaskTagDto> Tags { get; set; } = [];
    public IReadOnlyList<TaskListDto> Lists { get; set; } = [];
    public IReadOnlyList<TaskListItemDto> ListItems { get; set; } = [];
    public IReadOnlyList<WorkspaceAttachmentExportDto> Attachments { get; set; } = [];
    public int AttachmentCount { get; set; }
}

public sealed class WorkspaceAttachmentExportDto
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public int TaskId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string OriginalFileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    // WinUI local migration/offboarding uses this locally. Kanban API exports leave it empty.
    public string StoragePath { get; set; } = string.Empty;
}

public sealed class WorkspaceImportResponseDto
{
    public WorkspaceDto Workspace { get; set; } = new();
    public WorkspaceImportCountsDto Counts { get; set; } = new();
    public WorkspaceImportMappingsDto Mappings { get; set; } = new();
}

public sealed class WorkspaceImportCountsDto
{
    public int Boards { get; set; }
    public int Columns { get; set; }
    public int Tasks { get; set; }
    public int Steps { get; set; }
    public int ActivityEntries { get; set; }
    public int NoteVersions { get; set; }
    public int Dependencies { get; set; }
    public int Tags { get; set; }
    public int Lists { get; set; }
    public int ListItems { get; set; }
    public int Attachments { get; set; }
    public int AttachmentsSkipped { get; set; }
}

public sealed class WorkspaceImportMappingsDto
{
    public int WorkspaceId { get; set; }
    public Dictionary<int, int> Boards { get; set; } = [];
    public Dictionary<int, int> Columns { get; set; } = [];
    public Dictionary<int, int> Tasks { get; set; } = [];
    public Dictionary<int, int> Steps { get; set; } = [];
    public Dictionary<int, int> ActivityEntries { get; set; } = [];
    public Dictionary<int, int> NoteVersions { get; set; } = [];
    public Dictionary<int, int> Dependencies { get; set; } = [];
    public Dictionary<int, int> Tags { get; set; } = [];
    public Dictionary<int, int> Lists { get; set; } = [];
    public Dictionary<int, int> ListItems { get; set; } = [];
    public Dictionary<int, int> Attachments { get; set; } = [];
}
