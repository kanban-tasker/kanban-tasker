using KanbanTasker.DataAccess.Repositories.Contracts;
using NpgsqlTypes;

namespace KanbanTasker.DataAccess.Queries;

internal sealed record ImportColumn<T>(string Name, NpgsqlDbType Type, Func<T, object?> Value);

internal sealed record ImportInsertShape<T>(string Table, IReadOnlyList<ImportColumn<T>> Columns);

/// <summary>Fixed infrastructure mappings; no table, column or type comes from input.</summary>
internal static class WorkspaceImportInsertShapes
{
    internal static readonly ImportInsertShape<TaskImportRow> Tasks = new("Tasks",
    [
        new(nameof(TaskImportRow.BoardId), NpgsqlDbType.Integer, row => row.BoardId),
        new(nameof(TaskImportRow.CreatedAt), NpgsqlDbType.TimestampTz, row => row.CreatedAt),
        new(nameof(TaskImportRow.UpdatedAt), NpgsqlDbType.TimestampTz, row => row.UpdatedAt),
        new(nameof(TaskImportRow.StartAt), NpgsqlDbType.TimestampTz, row => row.StartAt),
        new(nameof(TaskImportRow.DueAt), NpgsqlDbType.TimestampTz, row => row.DueAt),
        new(nameof(TaskImportRow.EndAt), NpgsqlDbType.TimestampTz, row => row.EndAt),
        new(nameof(TaskImportRow.FinishedAt), NpgsqlDbType.TimestampTz, row => row.FinishedAt),
        new(nameof(TaskImportRow.ArchivedAt), NpgsqlDbType.TimestampTz, row => row.ArchivedAt),
        new(nameof(TaskImportRow.ReminderOffsetMinutes), NpgsqlDbType.Integer, row => row.ReminderOffsetMinutes),
        new(nameof(TaskImportRow.Title), NpgsqlDbType.Text, row => row.Title),
        new(nameof(TaskImportRow.Description), NpgsqlDbType.Text, row => row.Description),
        new(nameof(TaskImportRow.Category), NpgsqlDbType.Text, row => row.Category),
        new(nameof(TaskImportRow.PositionKey), NpgsqlDbType.Bigint, row => row.PositionKey),
        new(nameof(TaskImportRow.ColorKey), NpgsqlDbType.Text, row => row.ColorKey),
        new(nameof(TaskImportRow.Tags), NpgsqlDbType.Text, row => row.Tags),
        new(nameof(TaskImportRow.IsArchived), NpgsqlDbType.Boolean, row => row.IsArchived),
        new(nameof(TaskImportRow.IsTitleCollapsed), NpgsqlDbType.Boolean, row => row.IsTitleCollapsed),
        new(nameof(TaskImportRow.RecurrenceKind), NpgsqlDbType.Text, row => row.RecurrenceKind),
        new(nameof(TaskImportRow.RecurrenceBehavior), NpgsqlDbType.Text, row => row.RecurrenceBehavior),
        new(nameof(TaskImportRow.RecurrenceInterval), NpgsqlDbType.Integer, row => row.RecurrenceInterval),
        new(nameof(TaskImportRow.RecurrenceTargetColumn), NpgsqlDbType.Text, row => row.RecurrenceTargetColumn),
        new(nameof(TaskImportRow.RecurrenceSourceTaskId), NpgsqlDbType.Integer, row => row.RecurrenceSourceTaskId)
    ]);

    internal static readonly ImportInsertShape<StepImportRow> Steps = new("TaskSteps",
    [
        new(nameof(StepImportRow.TaskId), NpgsqlDbType.Integer, row => row.TaskId),
        new(nameof(StepImportRow.Title), NpgsqlDbType.Text, row => row.Title),
        new(nameof(StepImportRow.IsComplete), NpgsqlDbType.Boolean, row => row.IsComplete),
        new(nameof(StepImportRow.Position), NpgsqlDbType.Integer, row => row.Position),
        new(nameof(StepImportRow.CompletedAt), NpgsqlDbType.TimestampTz, row => row.CompletedAt)
    ]);

    internal static readonly ImportInsertShape<ActivityImportRow> Activity = new("TaskActivityEntries",
    [
        new(nameof(ActivityImportRow.TaskId), NpgsqlDbType.Integer, row => row.TaskId),
        new(nameof(ActivityImportRow.Body), NpgsqlDbType.Text, row => row.Body),
        new(nameof(ActivityImportRow.AuthorUserProfileId), NpgsqlDbType.Integer, row => row.AuthorUserProfileId),
        new(nameof(ActivityImportRow.AuthorDisplayName), NpgsqlDbType.Text, row => row.AuthorDisplayName),
        new(nameof(ActivityImportRow.CreatedAt), NpgsqlDbType.TimestampTz, row => row.CreatedAt),
        new(nameof(ActivityImportRow.UpdatedAt), NpgsqlDbType.TimestampTz, row => row.UpdatedAt),
        new(nameof(ActivityImportRow.DeletedAt), NpgsqlDbType.TimestampTz, row => row.DeletedAt)
    ]);

    internal static readonly ImportInsertShape<NoteImportRow> Notes = new("TaskNoteVersions",
    [
        new(nameof(NoteImportRow.TaskId), NpgsqlDbType.Integer, row => row.TaskId),
        new(nameof(NoteImportRow.Content), NpgsqlDbType.Text, row => row.Content),
        new(nameof(NoteImportRow.DocumentPath), NpgsqlDbType.Text, row => row.DocumentPath),
        new(nameof(NoteImportRow.Version), NpgsqlDbType.Integer, row => row.Version),
        new(nameof(NoteImportRow.CreatedAt), NpgsqlDbType.TimestampTz, row => row.CreatedAt)
    ]);

    internal static readonly ImportInsertShape<ListItemImportRow> ListItems = new("ListItems",
    [
        new(nameof(ListItemImportRow.ListId), NpgsqlDbType.Integer, row => row.ListId),
        new(nameof(ListItemImportRow.Title), NpgsqlDbType.Text, row => row.Title),
        new(nameof(ListItemImportRow.Notes), NpgsqlDbType.Text, row => row.Notes),
        new(nameof(ListItemImportRow.Tags), NpgsqlDbType.Text, row => row.Tags),
        new(nameof(ListItemImportRow.IsCompleted), NpgsqlDbType.Boolean, row => row.IsCompleted),
        new(nameof(ListItemImportRow.SortOrder), NpgsqlDbType.Integer, row => row.SortOrder),
        new(nameof(ListItemImportRow.DueAt), NpgsqlDbType.TimestampTz, row => row.DueAt),
        new(nameof(ListItemImportRow.CompletedAt), NpgsqlDbType.TimestampTz, row => row.CompletedAt),
        new(nameof(ListItemImportRow.CreatedAt), NpgsqlDbType.TimestampTz, row => row.CreatedAt),
        new(nameof(ListItemImportRow.UpdatedAt), NpgsqlDbType.TimestampTz, row => row.UpdatedAt),
        new(nameof(ListItemImportRow.ArchivedAt), NpgsqlDbType.TimestampTz, row => row.ArchivedAt),
        new(nameof(ListItemImportRow.RecurrenceKind), NpgsqlDbType.Text, row => row.RecurrenceKind),
        new(nameof(ListItemImportRow.RecurrenceInterval), NpgsqlDbType.Integer, row => row.RecurrenceInterval),
        new(nameof(ListItemImportRow.RecurrenceSourceItemId), NpgsqlDbType.Integer, row => row.RecurrenceSourceItemId)
    ]);
}
