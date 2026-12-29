namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IWorkspaceImportRow
{
    int SourceId { get; }
}

public sealed record ImportedRowId(int SourceId, int DatabaseId);

public sealed record ImportedRecurrenceLink(int DatabaseId, int SourceDatabaseId);

public sealed record TaskImportRow(
    int SourceId,
    int BoardId,
    DateTimeOffset? CreatedAt,
    DateTimeOffset? UpdatedAt,
    DateTimeOffset? StartAt,
    DateTimeOffset? DueAt,
    DateTimeOffset? EndAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset? ArchivedAt,
    int ReminderOffsetMinutes,
    string Title,
    string Description,
    string Category,
    long PositionKey,
    string ColorKey,
    string Tags,
    bool IsArchived,
    bool IsTitleCollapsed,
    string RecurrenceKind,
    string RecurrenceBehavior,
    int RecurrenceInterval,
    string RecurrenceTargetColumn,
    int? RecurrenceSourceTaskId) : IWorkspaceImportRow;

public sealed record StepImportRow(
    int SourceId,
    int TaskId,
    string Title,
    bool IsComplete,
    int Position,
    DateTimeOffset? CompletedAt) : IWorkspaceImportRow;

public sealed record ActivityImportRow(
    int SourceId,
    int TaskId,
    string Body,
    int? AuthorUserProfileId,
    string AuthorDisplayName,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    DateTimeOffset? DeletedAt) : IWorkspaceImportRow;

public sealed record NoteImportRow(
    int SourceId,
    int TaskId,
    string Content,
    string DocumentPath,
    int Version,
    DateTimeOffset CreatedAt) : IWorkspaceImportRow;

public sealed record ListItemImportRow(
    int SourceId,
    int ListId,
    string Title,
    string Notes,
    string Tags,
    bool IsCompleted,
    int SortOrder,
    DateTimeOffset? DueAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    DateTimeOffset? ArchivedAt,
    string RecurrenceKind,
    int RecurrenceInterval,
    int? RecurrenceSourceItemId) : IWorkspaceImportRow;
