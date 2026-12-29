using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfWorkspaceImportRepository
{
    private async Task ImportPostgresTaskRowsAsync(
        KanbanDbContext db,
        WorkspaceImportRequestDto request,
        WorkspaceImportMappingsDto mappings,
        CancellationToken cancellationToken)
    {
        var tasks = request.Tasks.Where(task => mappings.Boards.ContainsKey(task.BoardId))
            .Select(task => new TaskImportRow(
                SourceId: task.Id,
                BoardId: mappings.Boards[task.BoardId],
                CreatedAt: ToStorageUtc(task.CreatedAt),
                UpdatedAt: ToStorageUtc(task.UpdatedAt),
                StartAt: ToStorageUtc(task.StartAt),
                DueAt: ToStorageUtc(task.DueAt),
                EndAt: ToStorageUtc(task.EndAt),
                FinishedAt: ToStorageUtc(task.FinishedAt),
                ArchivedAt: ToStorageUtc(task.ArchivedAt),
                ReminderOffsetMinutes: task.ReminderOffsetMinutes,
                Title: task.Title,
                Description: task.Description,
                Category: task.Category,
                PositionKey: task.PositionKey,
                ColorKey: task.ColorKey,
                Tags: task.Tags,
                IsArchived: task.IsArchived,
                IsTitleCollapsed: task.IsTitleCollapsed,
                RecurrenceKind: task.RecurrenceKind,
                RecurrenceBehavior: task.RecurrenceBehavior,
                RecurrenceInterval: task.RecurrenceInterval,
                RecurrenceTargetColumn: task.RecurrenceTargetColumn,
                RecurrenceSourceTaskId: null)).ToArray();
        AddMappings(mappings.Tasks, await batchWriter.InsertTasksAsync(db, tasks, cancellationToken));

        var recurrence = request.Tasks
            .Where(task => task.RecurrenceSourceTaskId is { } sourceId
                && mappings.Tasks.ContainsKey(task.Id) && mappings.Tasks.ContainsKey(sourceId))
            .Select(task => new ImportedRecurrenceLink(
                mappings.Tasks[task.Id], mappings.Tasks[task.RecurrenceSourceTaskId!.Value])).ToArray();
        await batchWriter.SetTaskRecurrenceSourcesAsync(db, recurrence, cancellationToken);

        var steps = request.Steps.Where(step => mappings.Tasks.ContainsKey(step.TaskId))
            .Select(step => new StepImportRow(step.Id, mappings.Tasks[step.TaskId], step.Title,
                step.IsComplete, step.Position, ToStorageUtc(step.CompletedAt))).ToArray();
        AddMappings(mappings.Steps, await batchWriter.InsertStepsAsync(db, steps, cancellationToken));

        var activities = request.ActivityEntries
            .Where(activity => mappings.Tasks.ContainsKey(activity.TaskId) && activity.DeletedAt == null)
            .Select(activity => new ActivityImportRow(activity.Id, mappings.Tasks[activity.TaskId], activity.Body,
                AuthorUserProfileId: null,
                AuthorDisplayName: string.IsNullOrWhiteSpace(activity.AuthorDisplayName) ? "You" : activity.AuthorDisplayName,
                CreatedAt: activity.CreatedAt == default ? DateTimeOffset.UtcNow : ToStorageUtc(activity.CreatedAt),
                UpdatedAt: ToStorageUtc(activity.UpdatedAt),
                DeletedAt: null)).ToArray();
        AddMappings(mappings.ActivityEntries, await batchWriter.InsertActivityAsync(db, activities, cancellationToken));

        var notes = request.NoteVersions.Where(note => mappings.Tasks.ContainsKey(note.TaskId))
            .Select(note => new NoteImportRow(note.Id, mappings.Tasks[note.TaskId], note.Content,
                note.DocumentPath, note.Version,
                note.CreatedAt == default ? DateTimeOffset.UtcNow : ToStorageUtc(note.CreatedAt))).ToArray();
        AddMappings(mappings.NoteVersions, await batchWriter.InsertNotesAsync(db, notes, cancellationToken));
    }

    private async Task ImportPostgresListItemsAsync(
        KanbanDbContext db,
        WorkspaceImportRequestDto request,
        WorkspaceImportMappingsDto mappings,
        CancellationToken cancellationToken)
    {
        var items = request.ListItems.Where(item => mappings.Lists.ContainsKey(item.ListId))
            .Select(item => new ListItemImportRow(
                SourceId: item.Id,
                ListId: mappings.Lists[item.ListId],
                Title: item.Title,
                Notes: item.Notes,
                Tags: item.Tags,
                IsCompleted: item.IsCompleted,
                SortOrder: item.SortOrder,
                DueAt: ToStorageUtc(item.DueAt),
                CompletedAt: ToStorageUtc(item.CompletedAt),
                CreatedAt: item.CreatedAt == default ? DateTimeOffset.UtcNow : ToStorageUtc(item.CreatedAt),
                UpdatedAt: ToStorageUtc(item.UpdatedAt),
                ArchivedAt: ToStorageUtc(item.ArchivedAt),
                RecurrenceKind: item.RecurrenceKind,
                RecurrenceInterval: item.RecurrenceInterval,
                RecurrenceSourceItemId: null)).ToArray();
        AddMappings(mappings.ListItems, await batchWriter.InsertListItemsAsync(db, items, cancellationToken));

        var recurrence = request.ListItems
            .Where(item => item.RecurrenceSourceItemId is { } sourceId
                && mappings.ListItems.ContainsKey(item.Id) && mappings.ListItems.ContainsKey(sourceId))
            .Select(item => new ImportedRecurrenceLink(
                mappings.ListItems[item.Id], mappings.ListItems[item.RecurrenceSourceItemId!.Value])).ToArray();
        await batchWriter.SetListItemRecurrenceSourcesAsync(db, recurrence, cancellationToken);
    }

    private static void AddMappings(Dictionary<int, int> target, IReadOnlyList<ImportedRowId> rows)
    {
        foreach (var row in rows)
        {
            target.Add(row.SourceId, row.DatabaseId);
        }
    }
}
