using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class PostgresWorkspaceImportBatchWriter : IWorkspaceImportBatchWriter
{
    public Task<IReadOnlyList<ImportedRowId>> InsertTasksAsync(KanbanDbContext context,
        IReadOnlyList<TaskImportRow> rows, CancellationToken cancellationToken) =>
        PostgresImportBatchCommand.InsertAsync(context, rows, WorkspaceImportInsertShapes.Tasks, cancellationToken);

    public Task<IReadOnlyList<ImportedRowId>> InsertStepsAsync(KanbanDbContext context,
        IReadOnlyList<StepImportRow> rows, CancellationToken cancellationToken) =>
        PostgresImportBatchCommand.InsertAsync(context, rows, WorkspaceImportInsertShapes.Steps, cancellationToken);

    public Task<IReadOnlyList<ImportedRowId>> InsertActivityAsync(KanbanDbContext context,
        IReadOnlyList<ActivityImportRow> rows, CancellationToken cancellationToken) =>
        PostgresImportBatchCommand.InsertAsync(context, rows, WorkspaceImportInsertShapes.Activity, cancellationToken);

    public Task<IReadOnlyList<ImportedRowId>> InsertNotesAsync(KanbanDbContext context,
        IReadOnlyList<NoteImportRow> rows, CancellationToken cancellationToken) =>
        PostgresImportBatchCommand.InsertAsync(context, rows, WorkspaceImportInsertShapes.Notes, cancellationToken);

    public Task<IReadOnlyList<ImportedRowId>> InsertListItemsAsync(KanbanDbContext context,
        IReadOnlyList<ListItemImportRow> rows, CancellationToken cancellationToken) =>
        PostgresImportBatchCommand.InsertAsync(context, rows, WorkspaceImportInsertShapes.ListItems, cancellationToken);

    public Task SetTaskRecurrenceSourcesAsync(KanbanDbContext context,
        IReadOnlyList<ImportedRecurrenceLink> links, CancellationToken cancellationToken) =>
        PostgresImportBatchCommand.SetRecurrenceAsync(context, links, "Tasks", "RecurrenceSourceTaskId", cancellationToken);

    public Task SetListItemRecurrenceSourcesAsync(KanbanDbContext context,
        IReadOnlyList<ImportedRecurrenceLink> links, CancellationToken cancellationToken) =>
        PostgresImportBatchCommand.SetRecurrenceAsync(context, links, "ListItems", "RecurrenceSourceItemId", cancellationToken);
}
