using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public async Task<CollectionPageResult<TaskStepDto>> ReadTaskStepsAsync(
        CollectionPageRead read,
        int taskId,
        CancellationToken cancellationToken,
        int? anchorStepId = null,
        int? beforeStepId = null)
    {
        TaskStepPageCountsDto? counts = null;

        var result = await ReadAsync(read, async db =>
        {
            await RequireTaskAsync(db, read.WorkspaceId, taskId, cancellationToken);
            var query = db.Steps.AsNoTracking().Where(step => step.TaskId == taskId && step.Task!.Board!.WorkspaceId == read.WorkspaceId);

            var count = read.After is null ? await query.LongCountAsync(cancellationToken) : (long?)null;

            if (read.After is null)
            {
                counts = new(await query.LongCountAsync(step => step.IsComplete, cancellationToken));
            }

            var position = read.After;

            if (position is null && (anchorStepId ?? beforeStepId) is { } anchorId)
            {
                var anchor = await query.Where(step => step.Id == anchorId)
                    .Select(step => new { step.Id, step.Position }).SingleOrDefaultAsync(cancellationToken)
                    ?? throw MissingChildAnchor();
                position = new(anchor.Id, Order: anchor.Position);
            }

            var backward = beforeStepId.HasValue;
            var inclusive = read.After is null && anchorStepId.HasValue;

            var items = await OrderSteps(query, position, backward, inclusive).Take(read.PageSize + 1).ToListAsync(cancellationToken);

            var sliced = Slice(items.Select(step => step.ToDto()).ToList(), read.PageSize, step => new(step.Id, Order: step.Position), count);

            return backward
                ? ((IReadOnlyList<TaskStepDto>)sliced.Items.Reverse().ToArray(), sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts)
                : sliced;
        }, cancellationToken);

        return result with
        {
            StepCounts = counts
        };
    }

    private static IOrderedQueryable<TaskStepEntity> OrderSteps(
        IQueryable<TaskStepEntity> query,
        PagePosition? position,
        bool backward,
        bool inclusive)
    {
        if (position is not null)
        {
            query = backward
                ? query.Where(step => step.Position < position.Order || (step.Position == position.Order && step.Id < position.Id))
                : query.Where(step => step.Position > position.Order ||
                    (step.Position == position.Order && (step.Id > position.Id || (inclusive && step.Id == position.Id))));
        }

        return backward
            ? query.OrderByDescending(step => step.Position).ThenByDescending(step => step.Id)
            : query.OrderBy(step => step.Position).ThenBy(step => step.Id);
    }

    public Task<CollectionPageResult<TaskNoteVersionDto>> ReadTaskNotesAsync(
        CollectionPageRead read,
        int taskId,
        CancellationToken cancellationToken,
        int? anchorNoteVersionId = null,
        int? beforeNoteVersionId = null) =>
        ReadAsync(read, async db =>
        {
            await RequireTaskAsync(db, read.WorkspaceId, taskId, cancellationToken);
            var query = db.NoteVersions.AsNoTracking().Where(note => note.TaskId == taskId && note.Task!.Board!.WorkspaceId == read.WorkspaceId);

            var count = read.After is null ? await query.LongCountAsync(cancellationToken) : (long?)null;

            var position = read.After;

            if (position is null && (anchorNoteVersionId ?? beforeNoteVersionId) is { } anchorId)
            {
                var anchor = await query.Where(note => note.Id == anchorId)
                    .Select(note => new { note.Id, note.Version }).SingleOrDefaultAsync(cancellationToken)
                    ?? throw MissingChildAnchor();
                position = new(anchor.Id, Order: anchor.Version);
            }

            var backward = beforeNoteVersionId.HasValue;
            var inclusive = read.After is null && anchorNoteVersionId.HasValue;

            var items = await OrderNotes(query, position, backward, inclusive).Take(read.PageSize + 1).ToListAsync(cancellationToken);

            var sliced = Slice(items.Select(note => note.ToDto()).ToList(), read.PageSize, note => new(note.Id, Order: note.Version), count);

            return backward
                ? ((IReadOnlyList<TaskNoteVersionDto>)sliced.Items.Reverse().ToArray(), sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts)
                : sliced;
        }, cancellationToken);

    private static IOrderedQueryable<TaskNoteVersionEntity> OrderNotes(
        IQueryable<TaskNoteVersionEntity> query,
        PagePosition? position,
        bool backward,
        bool inclusive)
    {
        if (position is not null)
        {
            query = backward
                ? query.Where(note => note.Version > position.Order || (note.Version == position.Order && note.Id > position.Id))
                : query.Where(note => note.Version < position.Order ||
                    (note.Version == position.Order && (note.Id < position.Id || (inclusive && note.Id == position.Id))));
        }

        return backward
            ? query.OrderBy(note => note.Version).ThenBy(note => note.Id)
            : query.OrderByDescending(note => note.Version).ThenByDescending(note => note.Id);
    }

    public Task<CollectionPageResult<TaskAttachmentDto>> ReadTaskAttachmentsAsync(
        CollectionPageRead read,
        int taskId,
        CancellationToken cancellationToken,
        int? anchorAttachmentId = null,
        int? beforeAttachmentId = null) =>
        ReadAsync(read, async db =>
        {
            await RequireTaskAsync(db, read.WorkspaceId, taskId, cancellationToken);
            var query = db.Attachments.AsNoTracking().Where(attachment => attachment.TaskId == taskId && attachment.WorkspaceId == read.WorkspaceId &&
                attachment.Task!.Board!.WorkspaceId == read.WorkspaceId && attachment.DeletedAt == null && attachment.UploadStatus == "active");

            var count = read.After is null ? await query.LongCountAsync(cancellationToken) : (long?)null;

            var position = read.After;

            if (position is null && (anchorAttachmentId ?? beforeAttachmentId) is { } anchorId)
            {
                var anchor = await query.Where(attachment => attachment.Id == anchorId)
                    .Select(attachment => new { attachment.Id, attachment.CreatedAt }).SingleOrDefaultAsync(cancellationToken)
                    ?? throw new CollectionPageException("paging_resource_not_found", "The requested collection anchor was not found.");
                position = new(anchor.Id, Time: anchor.CreatedAt);
            }

            var backward = beforeAttachmentId.HasValue;
            var inclusive = read.After is null && anchorAttachmentId.HasValue;

            var ordered = OrderAttachments(db.Database.IsSqlite(), query, position, backward, inclusive);

            var items = await ordered.Take(read.PageSize + 1).ToListAsync(cancellationToken);

            var sliced = Slice(items.Select(attachment => attachment.ToDto()).ToList(), read.PageSize, attachment => new(attachment.Id, Time: attachment.CreatedAt), count);

            return backward
                ? ((IReadOnlyList<TaskAttachmentDto>)sliced.Items.Reverse().ToArray(), sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts)
                : sliced;
        }, cancellationToken);

    private static IOrderedQueryable<TaskAttachmentEntity> OrderAttachments(
        bool sqlite,
        IQueryable<TaskAttachmentEntity> query,
        PagePosition? position,
        bool backward,
        bool inclusive)
    {
        if (position is not null)
        {
            RequireTime(position);
            query = FilterAttachments(sqlite, query, position, backward, inclusive);
        }

        if (sqlite)
        {
            return backward
                ? query.OrderBy(attachment => SqliteDateFunctions.UtcTicks(attachment.CreatedAt)).ThenBy(attachment => attachment.Id)
                : query.OrderByDescending(attachment => SqliteDateFunctions.UtcTicks(attachment.CreatedAt)).ThenByDescending(attachment => attachment.Id);
        }

        return backward
            ? query.OrderBy(attachment => attachment.CreatedAt).ThenBy(attachment => attachment.Id)
            : query.OrderByDescending(attachment => attachment.CreatedAt).ThenByDescending(attachment => attachment.Id);
    }

    private static IQueryable<TaskAttachmentEntity> FilterAttachments(
        bool sqlite,
        IQueryable<TaskAttachmentEntity> query,
        PagePosition position,
        bool backward,
        bool inclusive)
    {
        if (sqlite)
        {
            return backward
                ? query.Where(attachment => SqliteDateFunctions.UtcTicks(attachment.CreatedAt) > SqliteDateFunctions.UtcTicks(position.Time) ||
                    (SqliteDateFunctions.UtcTicks(attachment.CreatedAt) == SqliteDateFunctions.UtcTicks(position.Time) && attachment.Id > position.Id))
                : query.Where(attachment => SqliteDateFunctions.UtcTicks(attachment.CreatedAt) < SqliteDateFunctions.UtcTicks(position.Time) ||
                    (SqliteDateFunctions.UtcTicks(attachment.CreatedAt) == SqliteDateFunctions.UtcTicks(position.Time) &&
                        (attachment.Id < position.Id || (inclusive && attachment.Id == position.Id))));
        }

        return backward
            ? query.Where(attachment => attachment.CreatedAt > position.Time || (attachment.CreatedAt == position.Time && attachment.Id > position.Id))
            : query.Where(attachment => attachment.CreatedAt < position.Time || (attachment.CreatedAt == position.Time &&
                (attachment.Id < position.Id || (inclusive && attachment.Id == position.Id))));
    }

    private static async Task RequireTaskAsync(
        KanbanDbContext db,
        int workspaceId,
        int taskId,
        CancellationToken cancellationToken) =>
        RequireChild(await db.Tasks.AnyAsync(task => task.Id == taskId && task.Board!.WorkspaceId == workspaceId, cancellationToken));

    private static CollectionPageException MissingChildAnchor() =>
        new("paging_resource_not_found", "The requested collection anchor was not found.");
}
