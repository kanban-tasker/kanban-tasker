namespace KanbanTasker.DataAccess.Repositories.Contracts;

/// <summary>
/// Optimized PostgreSQL persistence selected by the import repository. Owns no
/// authorization, transaction, connection lifetime, receipt or retry policy.
/// Other providers retain the repository's existing tracked EF path.
/// </summary>
public interface IWorkspaceImportBatchWriter
{
    Task<IReadOnlyList<ImportedRowId>> InsertTasksAsync(KanbanDbContext context,
        IReadOnlyList<TaskImportRow> rows, CancellationToken cancellationToken);

    Task<IReadOnlyList<ImportedRowId>> InsertStepsAsync(KanbanDbContext context,
        IReadOnlyList<StepImportRow> rows, CancellationToken cancellationToken);

    Task<IReadOnlyList<ImportedRowId>> InsertActivityAsync(KanbanDbContext context,
        IReadOnlyList<ActivityImportRow> rows, CancellationToken cancellationToken);

    Task<IReadOnlyList<ImportedRowId>> InsertNotesAsync(KanbanDbContext context,
        IReadOnlyList<NoteImportRow> rows, CancellationToken cancellationToken);

    Task<IReadOnlyList<ImportedRowId>> InsertListItemsAsync(KanbanDbContext context,
        IReadOnlyList<ListItemImportRow> rows, CancellationToken cancellationToken);

    Task SetTaskRecurrenceSourcesAsync(KanbanDbContext context,
        IReadOnlyList<ImportedRecurrenceLink> links, CancellationToken cancellationToken);

    Task SetListItemRecurrenceSourcesAsync(KanbanDbContext context,
        IReadOnlyList<ImportedRecurrenceLink> links, CancellationToken cancellationToken);
}
