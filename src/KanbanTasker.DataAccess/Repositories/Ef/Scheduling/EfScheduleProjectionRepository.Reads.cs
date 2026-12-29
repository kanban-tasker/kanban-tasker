using System.Text.Json;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfScheduleProjectionRepository
{
    public async Task<ScheduleProjectionSourceBatch> ReadSourceBatchAsync(ScheduleProjectionWork work, int batchSize, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var entity = await Owned(db, work.State.Id, work.AttemptToken).AsNoTracking().SingleOrDefaultAsync(cancellationToken)
            ?? throw Error("paging_projection_ownership_lost", "Calendar preparation ownership changed.");
        await RequireVersionAsync(db, entity, cancellationToken);
        var request = work.Query;
        var workspaces = db.WorkspaceMembers.Where(member => member.UserProfileId == work.State.AccountId && member.Workspace != null &&
            member.Workspace.ArchivedAt == null && member.Workspace.DeletionToken == null).Select(member => member.WorkspaceId);
        if (request.Scope == AgendaScope.Current) workspaces = workspaces.Where(id => id == request.WorkspaceId);
        var query = db.Tasks.AsNoTracking().Where(task => task.Id > work.LastTaskId && task.Board != null &&
            task.Board.ArchivedAt == null && task.Board.WorkspaceId != null && workspaces.Contains(task.Board.WorkspaceId.Value) &&
            (request.IncludeArchived || !task.IsArchived) && (!request.ExcludeCompleted || task.FinishedAt == null));
        if (request.BoardId is { } boardId) query = query.Where(task => task.BoardId == boardId);
        if (!string.IsNullOrEmpty(request.ColumnName) && !request.ColumnName.Equals("All", StringComparison.OrdinalIgnoreCase))
            query = query.Where(task => task.Category == request.ColumnName);
        if (!string.IsNullOrEmpty(request.Priority) && !request.Priority.Equals("All", StringComparison.OrdinalIgnoreCase))
            query = query.Where(task => task.ColorKey == request.Priority);
        if (!string.IsNullOrEmpty(request.Tag)) query = query.Where(task => task.Tags.Contains(request.Tag));
        if (!string.IsNullOrEmpty(request.Query))
        {
            var collation = PagingTextFunctions.Collation(db);
            query = query.Where(task => EF.Functions.Collate(PagingTextFunctions.Fold(task.Title), collation).Contains(PagingTextFunctions.Fold(request.Query)) ||
                EF.Functions.Collate(PagingTextFunctions.Fold(task.Description), collation).Contains(PagingTextFunctions.Fold(request.Query)) ||
                EF.Functions.Collate(PagingTextFunctions.Fold(task.Tags), collation).Contains(PagingTextFunctions.Fold(request.Query)) ||
                EF.Functions.Collate(PagingTextFunctions.Fold(task.Category), collation).Contains(PagingTextFunctions.Fold(request.Query)));
        }

        // Include recurrence seeds irrespective of the original anchor. The domain builder
        // applies the exact requested window and display-offset rules to each bounded batch.
        var from = request.From!.Value.AddDays(-1).ToUniversalTime();
        var to = request.To!.Value.AddDays(1).ToUniversalTime();
        var fromTicks = from.UtcTicks;
        var toTicks = to.UtcTicks;
        if (db.Database.IsSqlite())
        {
            query = query.Where(task => task.RecurrenceKind != "None" ||
                (request.DisplayMode != ScheduleDisplayMode.Starts && request.DisplayMode != ScheduleDisplayMode.WorkBlocks && SqliteDateFunctions.UtcTicks(task.DueAt) >= fromTicks && SqliteDateFunctions.UtcTicks(task.DueAt) < toTicks) ||
                (request.DisplayMode != ScheduleDisplayMode.DueTasks && request.DisplayMode != ScheduleDisplayMode.WorkBlocks && SqliteDateFunctions.UtcTicks(task.StartAt) >= fromTicks && SqliteDateFunctions.UtcTicks(task.StartAt) < toTicks) ||
                (request.DisplayMode != ScheduleDisplayMode.DueTasks && request.DisplayMode != ScheduleDisplayMode.Starts && SqliteDateFunctions.UtcTicks(task.StartAt) < toTicks && SqliteDateFunctions.UtcTicks(task.EndAt) > fromTicks));
        }
        else
        {
            query = query.Where(task => task.RecurrenceKind != "None" ||
                (request.DisplayMode != ScheduleDisplayMode.Starts && request.DisplayMode != ScheduleDisplayMode.WorkBlocks && task.DueAt >= from && task.DueAt < to) ||
                (request.DisplayMode != ScheduleDisplayMode.DueTasks && request.DisplayMode != ScheduleDisplayMode.WorkBlocks && task.StartAt >= from && task.StartAt < to) ||
                (request.DisplayMode != ScheduleDisplayMode.DueTasks && request.DisplayMode != ScheduleDisplayMode.Starts && task.StartAt < to && task.EndAt > from));
        }

        var tasks = await query.OrderBy(task => task.Id).Take(batchSize + 1).Select(task => new AgendaTaskDto
        {
            Id = task.Id,
            BoardId = task.BoardId,
            WorkspaceId = task.Board!.WorkspaceId!.Value,
            WorkspaceName = task.Board.Workspace!.Name,
            BoardName = task.Board.Name,
            ColumnName = task.Category,
            Title = task.Title,
            Description = task.Description,
            Category = task.Category,
            PositionKey = task.PositionKey,
            ColorKey = task.ColorKey,
            Tags = task.Tags,
            IsArchived = task.IsArchived,
            IsTitleCollapsed = task.IsTitleCollapsed,
            CreatedAt = task.CreatedAt,
            UpdatedAt = task.UpdatedAt,
            StartAt = task.StartAt,
            DueAt = task.DueAt,
            EndAt = task.EndAt,
            FinishedAt = task.FinishedAt,
            ArchivedAt = task.ArchivedAt,
            ReminderOffsetMinutes = task.ReminderOffsetMinutes,
            RecurrenceKind = task.RecurrenceKind,
            RecurrenceBehavior = task.RecurrenceBehavior,
            RecurrenceInterval = task.RecurrenceInterval,
            RecurrenceTargetColumn = task.RecurrenceTargetColumn,
            RecurrenceSourceTaskId = task.RecurrenceSourceTaskId,
            ChecklistCount = task.Steps.Count,
            CompletedChecklistCount = task.Steps.Count(step => step.IsComplete)
        }).ToListAsync(cancellationToken);
        await RequireVersionAsync(db, entity, cancellationToken);
        var hasMore = tasks.Count > batchSize;
        if (hasMore) tasks.RemoveAt(tasks.Count - 1);
        return new(tasks, hasMore);
    }

    public async Task<CollectionPageResult<ScheduleOccurrenceDto>> ReadPageAsync(int accountId, Guid projectionId, int pageSize, PagePosition? after, CancellationToken cancellationToken,
        ScheduleOccurrenceSeekQuery? occurrenceSeek = null)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var entity = await db.ScheduleProjections.AsNoTracking().SingleOrDefaultAsync(row => row.Id == projectionId && row.UserProfileId == accountId, cancellationToken)
            ?? throw ProjectionChanged();
        if (entity.Status != "ready") throw Error("paging_projection_preparing", "Calendar preparation is not complete.");
        if (entity.WorkflowVersion != CurrentWorkflowVersion || entity.ExpiresAt <= await DatabaseClock.GetUtcNowAsync(db, cancellationToken))
            throw Error("paging_collection_changed", "Calendar results expired. Refresh this view.");
        await RequireVersionAsync(db, entity, cancellationToken);
        RequireOccurrencePin(entity, occurrenceSeek);
        var query = db.ScheduleProjectionOccurrences.AsNoTracking().Where(row => row.ProjectionId == projectionId);
        var before = occurrenceSeek?.BeforeOccurrenceOrdinal is not null;
        var anchor = await ResolveOccurrenceAnchorAsync(query, occurrenceSeek, cancellationToken);
        if (anchor is not null) query = GlobalOccurrencePositionQuery(query, GlobalOccurrencePosition(anchor), before, inclusive: !before);
        if (after is not null) query = GlobalOccurrencePositionQuery(query, after, before);
        var rows = await OrderGlobalOccurrences(query, before).Take(pageSize + 1).ToListAsync(cancellationToken);
        var hasMore = rows.Count > pageSize;
        if (hasMore) rows.RemoveAt(rows.Count - 1);
        PagePosition? next = hasMore ? GlobalOccurrencePosition(rows[^1]) : null;
        if (before) rows.Reverse();
        var items = rows.Select(ReadOccurrence).ToArray();
        var tagDisplay = await TagDisplayProjection.ReadPageAsync(db, 0, items, cancellationToken);
        await RequireVersionAsync(db, entity, cancellationToken);
        var now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        if (entity.ExpiresAt <= now.UtcDateTime) throw ProjectionChanged();
        foreach (var item in items) item.IsOverdue = !item.IsCompleted && item.EndsAt < now;
        return new(items, next, entity.SourceVersion, after is null ? entity.ItemCount : null)
        {
            TagDisplay = tagDisplay
        };
    }
}
