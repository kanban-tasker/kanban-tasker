using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    private static async Task<List<TaskPageRow>> ReadTaskPageRowsAsync(
        KanbanDbContext db,
        IQueryable<TaskEntity> ordered,
        int pageSize,
        string sort,
        string timeZone,
        bool includeMetadata,
        CancellationToken cancellationToken)
    {
        // Seek and sort narrow keys first. Child previews/counts must not participate
        // in the collection-wide sort, especially the time-zone scalar expression.
        var keys = await ordered.Take(pageSize + 1).Select(task => new
        {
            task.Id,
            DueSortTicks = sort == "due-date"
                ? TaskDueSortFunctions.SortTicks(task.DueAt, task.StartAt, task.EndAt, timeZone) : null
        }).ToListAsync(cancellationToken);

        if (keys.Count == 0)
        {
            return [];
        }

        var ids = keys.Select(key => key.Id).ToArray();
        var summaries = await ReadTaskPageSummaries(db.Tasks.AsNoTracking().Where(task => ids.Contains(task.Id)),
            ids, includeMetadata).ToDictionaryAsync(task => task.Id, cancellationToken);

        if (summaries.Count != keys.Count)
        {
            throw Changed();
        }

        return keys.Select(key => new TaskPageRow(summaries[key.Id], key.DueSortTicks)).ToList();
    }

    private static IQueryable<TaskSummaryDto> ReadTaskPageSummaries(
        IQueryable<TaskEntity> query,
        int[] pageTaskIds,
        bool includeMetadata) =>
        query.Select(task => new TaskSummaryDto(task.Id, task.BoardId, task.Title,
            task.Description.Length > 256 ? task.Description.Substring(0, 256) : task.Description,
            task.Category, task.PositionKey, task.ColorKey, task.Tags, task.IsArchived, task.IsTitleCollapsed,
            task.CreatedAt, task.UpdatedAt, task.StartAt, task.DueAt, task.EndAt, task.FinishedAt, task.ArchivedAt,
            task.Steps.Count(), task.Steps.Count(step => step.IsComplete), task.Attachments.Count(),
            task.ReminderOffsetMinutes, task.RecurrenceKind, task.RecurrenceBehavior, task.RecurrenceInterval,
            task.RecurrenceTargetColumn, task.RecurrenceSourceTaskId,
            task.Steps.Where(step => pageTaskIds.Contains(step.TaskId))
                .OrderBy(step => step.Position).ThenBy(step => step.Id).Take(3)
                .Select(step => new TaskStepPreviewDto(step.Id, step.Title, step.IsComplete, step.Position)).ToList(),
            includeMetadata ? new TaskMetadataDto
            {
                Id = task.Id,
                BoardId = task.BoardId,
                Title = task.Title,
                Description = task.Description,
                Category = task.Category,
                PositionKey = task.PositionKey,
                ColorKey = task.ColorKey,
                Tags = task.Tags,
                CreatedAt = task.CreatedAt,
                UpdatedAt = task.UpdatedAt,
                StartAt = task.StartAt,
                DueAt = task.DueAt,
                EndAt = task.EndAt,
                FinishedAt = task.FinishedAt,
                ArchivedAt = task.ArchivedAt,
                ReminderOffsetMinutes = task.ReminderOffsetMinutes,
                IsArchived = task.IsArchived,
                IsTitleCollapsed = task.IsTitleCollapsed,
                RecurrenceKind = task.RecurrenceKind,
                RecurrenceBehavior = task.RecurrenceBehavior,
                RecurrenceInterval = task.RecurrenceInterval,
                RecurrenceTargetColumn = task.RecurrenceTargetColumn,
                RecurrenceSourceTaskId = task.RecurrenceSourceTaskId
            } : null));
}
