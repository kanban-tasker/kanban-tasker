namespace KanbanTasker.Shared.Dto;

/// <summary>Portable import-field limits shared by snapshot preparation and the API boundary.</summary>
public static class WorkspaceImportFieldValidator
{
    public static string? GetError(WorkspaceImportRequestDto? payload)
    {
        if (payload?.Workspace is null) return Invalid("workspace");
        if (!Text(payload.Workspace.Name, 160) || !Text(payload.Workspace.Description, 500, true)) return Invalid("workspace");
        if (!Rows(payload.Boards, row => Text(row.Name, 160) && Text(row.Notes, 2048, true))) return Invalid("board");
        if (!Rows(payload.Columns, row => Text(row.ColumnName, 120) && Text(row.ColorHex, 16))) return Invalid("column");
        if (!Rows(payload.Tasks, ValidTask)) return Invalid("task");
        if (!Rows(payload.Steps, row => Text(row.Title, 500))) return Invalid("step");
        return GetContentError(payload);
    }

    private static string? GetContentError(WorkspaceImportRequestDto payload)
    {
        if (!Rows(payload.ActivityEntries, row => Text(row.Body, 4000) && Text(row.AuthorDisplayName, 220, true))) return Invalid("activity");
        if (!Rows(payload.NoteVersions, row => Text(row.Content, int.MaxValue) && Text(row.DocumentPath, 1024))) return Invalid("note");
        if (!Rows(payload.Tags, row => Text(row.Name, 120) && Text(row.NormalizedName, 120, true) && Text(row.ColorHex, 16))) return Invalid("tag");
        if (!Rows(payload.Lists, row => Text(row.Name, 160) && Text(row.Notes, 2048) && Text(row.ColorHex, 16) && Text(row.IconKey, 64))) return Invalid("list");
        if (!Rows(payload.ListItems, row => Text(row.Title, 240) && Text(row.Notes, 8000) && Text(row.Tags, 2000) && Text(row.RecurrenceKind, 40))) return Invalid("list item");
        if (!Rows(payload.Attachments, row => Text(row.FileName, 260) && Text(row.OriginalFileName, 260)
            && Text(row.ContentType, 120) && Text(row.Sha256, 128) && Text(row.StoragePath, 1024))) return Invalid("attachment");
        return null;
    }

    private static bool ValidTask(TaskDto row) =>
        Text(row.Title, 240) && Text(row.Description, 8000) && Text(row.Category, 120)
        && Text(row.ColorKey, 32) && Text(row.Tags, 2000) && Text(row.RecurrenceKind, 40)
        && Text(row.RecurrenceBehavior, 80) && Text(row.RecurrenceTargetColumn, 120);

    private static bool Rows<T>(IReadOnlyList<T>? rows, Func<T, bool> valid) =>
        rows is not null && rows.All(row => row is not null && valid(row));

    private static bool Text(string? value, int limit, bool allowNull = false) =>
        value is null ? allowNull : value.Length <= limit && !value.Contains('\0');

    private static string Invalid(string kind) =>
        $"A local {kind} field is missing, too long, or contains unsupported text. Correct the local data before starting a new move; nothing was imported.";
}
