using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfScheduleProjectionRepository
{
    public async Task<CollectionPageResult<ScheduleFacetDto>> ReadFacetsAsync(int accountId, Guid projectionId,
        string kind, string query, int pageSize, PagePosition? after, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var projection = await db.ScheduleProjections.AsNoTracking().SingleOrDefaultAsync(row => row.Id == projectionId && row.UserProfileId == accountId,
            cancellationToken) ?? throw Error("paging_resource_not_found", "Calendar preparation was not found.");
        if (projection.Status != "ready") throw Error("paging_projection_preparing", "Calendar preparation is not complete.");
        if (projection.WorkflowVersion != CurrentWorkflowVersion || projection.ExpiresAt <= await DatabaseClock.GetUtcNowAsync(db, cancellationToken))
            throw Error("paging_collection_changed", "Calendar results expired or need a compatible refresh.");
        await RequireVersionAsync(db, projection, cancellationToken);
        var collation = PagingTextFunctions.Collation(db);
        var normalized = query.ToUpperInvariant();
        var rows = db.ScheduleProjectionFacets.AsNoTracking().Where(row => row.ProjectionId == projectionId && row.Kind == kind &&
            EF.Functions.Collate(row.NormalizedValue, collation).Contains(normalized));
        var count = after is null ? await rows.LongCountAsync(cancellationToken) : (long?)null;
        if (after is not null)
        {
            var anchor = await rows.SingleOrDefaultAsync(row => row.Ordinal == after.Id, cancellationToken);
            if (anchor is null)
            {
                await RequireVersionAsync(db, projection, cancellationToken);
                throw Error("paging_cursor_invalid", "The facet cursor is invalid.");
            }
            rows = rows.Where(row => row.Rank > anchor.Rank || (row.Rank == anchor.Rank &&
                (string.Compare(EF.Functions.Collate(row.NormalizedValue, collation), anchor.NormalizedValue) > 0 ||
                (EF.Functions.Collate(row.NormalizedValue, collation) == anchor.NormalizedValue && row.Ordinal > anchor.Ordinal))));
        }
        var items = await rows.OrderBy(row => row.Rank).ThenBy(row => EF.Functions.Collate(row.NormalizedValue, collation))
            .ThenBy(row => row.Ordinal).Take(pageSize + 1).ToListAsync(cancellationToken);
        var more = items.Count > pageSize;
        if (more) items.RemoveAt(items.Count - 1);
        await RequireVersionAsync(db, projection, cancellationToken);
        if (projection.ExpiresAt <= await DatabaseClock.GetUtcNowAsync(db, cancellationToken))
            throw Error("paging_collection_changed", "Calendar results expired. Refresh this view.");
        return new(items.Select(row => new ScheduleFacetDto(row.Value, row.BoardId, row.WorkspaceId)).ToArray(),
            more ? new PagePosition(items[^1].Ordinal, string.Empty) : null, projection.SourceVersion, count);
    }
}
