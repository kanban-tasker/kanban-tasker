using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public async Task<TaskMetadataDto> ReadTaskMetadataAsync(
        int accountId,
        int workspaceId,
        int taskId,
        CancellationToken cancellationToken)
    {
        var result = await ReadAsync(new(accountId, workspaceId, 1, null, null), async db =>
        {
            var items = await db.Tasks.AsNoTracking()
                .Where(task => task.Id == taskId && task.Board != null && task.Board.WorkspaceId == workspaceId)
                .Select(task => new TaskMetadataDto
                {
                    Id = task.Id,
                    BoardId = task.BoardId,
                    CreatedAt = task.CreatedAt,
                    UpdatedAt = task.UpdatedAt,
                    StartAt = task.StartAt,
                    DueAt = task.DueAt,
                    EndAt = task.EndAt,
                    FinishedAt = task.FinishedAt,
                    ArchivedAt = task.ArchivedAt,
                    ReminderOffsetMinutes = task.ReminderOffsetMinutes,
                    Title = task.Title,
                    Description = task.Description,
                    Category = task.Category,
                    PositionKey = task.PositionKey,
                    ColorKey = task.ColorKey,
                    Tags = task.Tags,
                    IsArchived = task.IsArchived,
                    IsTitleCollapsed = task.IsTitleCollapsed,
                    RecurrenceKind = task.RecurrenceKind,
                    RecurrenceBehavior = task.RecurrenceBehavior,
                    RecurrenceInterval = task.RecurrenceInterval,
                    RecurrenceTargetColumn = task.RecurrenceTargetColumn,
                    RecurrenceSourceTaskId = task.RecurrenceSourceTaskId
                }).ToListAsync(cancellationToken);
            RequireChild(items.Count == 1);

            return Slice(items, 1, item => new(item.Id), null);
        }, cancellationToken);

        return result.Items[0] with { TagDisplay = result.TagDisplay };
    }
}
