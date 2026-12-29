using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public Task<CollectionPageResult<TaskTagDto>> ReadTagsAsync(
        CollectionPageRead read,
        string query,
        CancellationToken cancellationToken,
        int? anchorTagId = null,
        int? beforeTagId = null) => ReadAsync(read, async db =>
        {
            await RequireTagCatalogReadyAsync(db, read.WorkspaceId, cancellationToken);
            var collation = PagingTextCollation(db);
            var tags = db.Tags.AsNoTracking().Where(tag => tag.WorkspaceId == read.WorkspaceId);

            if (query.Length > 0)
            {
                tags = tags.Where(tag => EF.Functions.Collate(PagingTextFunctions.Fold(tag.Name), collation)
                    .Contains(PagingTextFunctions.Fold(query)));
            }

            var count = read.After is null ? await tags.LongCountAsync(cancellationToken) : (long?)null;

            var position = read.After;

            if (position is null && (anchorTagId ?? beforeTagId) is int anchorId)
            {
                var anchor = await tags.Where(tag => tag.Id == anchorId).Select(tag => new { tag.Id, tag.Name })
                    .SingleOrDefaultAsync(cancellationToken) ?? throw MissingChildAnchor();
                position = new(anchor.Id, anchor.Name);
            }

            var backward = beforeTagId.HasValue;

            if (position is not null)
            {
                tags = FilterTagPosition(tags, position, collation, backward,
                read.After is null && anchorTagId.HasValue);
            }

            var ordered = backward
                ? tags.OrderByDescending(tag => EF.Functions.Collate(PagingTextFunctions.Fold(tag.Name), collation)).ThenByDescending(tag => tag.Id)
                : tags.OrderBy(tag => EF.Functions.Collate(PagingTextFunctions.Fold(tag.Name), collation)).ThenBy(tag => tag.Id);

            var rows = await ordered.Take(read.PageSize + 1).ToListAsync(cancellationToken);

            var sliced = Slice(rows.Select(tag => tag.ToDto()).ToList(), read.PageSize, tag => new(tag.Id, tag.Name), count);

            return backward
                ? ((IReadOnlyList<TaskTagDto>)sliced.Items.Reverse().ToArray(), sliced.Next, sliced.Count, sliced.Counts, sliced.ItemCounts)
                : sliced;
        }, cancellationToken);

    private static IQueryable<TaskTagEntity> FilterTagPosition(
        IQueryable<TaskTagEntity> tags,
        PagePosition position,
        string collation,
        bool backward,
        bool inclusive) => backward
            ? tags.Where(tag => string.Compare(EF.Functions.Collate(PagingTextFunctions.Fold(tag.Name), collation), PagingTextFunctions.Fold(position.Text)) < 0 ||
                (EF.Functions.Collate(PagingTextFunctions.Fold(tag.Name), collation) == PagingTextFunctions.Fold(position.Text) && tag.Id < position.Id))
            : tags.Where(tag => string.Compare(EF.Functions.Collate(PagingTextFunctions.Fold(tag.Name), collation), PagingTextFunctions.Fold(position.Text)) > 0 ||
                (EF.Functions.Collate(PagingTextFunctions.Fold(tag.Name), collation) == PagingTextFunctions.Fold(position.Text) &&
                    (tag.Id > position.Id || (inclusive && tag.Id == position.Id))));

    public Task<CollectionPageResult<SelectedTagDto>> ReadTagSelectionAsync(
        CollectionPageRead read,
        IReadOnlyList<string> names,
        CancellationToken cancellationToken) => ReadAsync(read, async db =>
        {
            await RequireTagCatalogReadyAsync(db, read.WorkspaceId, cancellationToken);
            var matches = await TagSelectionQueries.ReadAsync(db, read.WorkspaceId, names, cancellationToken);
            var ids = matches.Where(match => match.Id.HasValue).Select(match => match.Id!.Value).Distinct().ToArray();
            var tags = await db.Tags.AsNoTracking().Where(tag => tag.WorkspaceId == read.WorkspaceId && ids.Contains(tag.Id))
                .Take(1000).ToDictionaryAsync(tag => tag.Id, cancellationToken);

            var result = matches.Select(match => new SelectedTagDto(match.Name,
                match.Id is { } id && tags.TryGetValue(id, out var tag) ? tag.ToDto() : null)).ToArray();
            // Input text is bounded to 2000 characters. This is exact selection hydration,
            // not a paged catalog; never truncate selected legacy/unknown names.
            return ((IReadOnlyList<SelectedTagDto>)result, (PagePosition?)null, (long?)result.Length, (PageCountsDto?)null, (ListItemPageCountsDto?)null);
        }, cancellationToken);

    private static async Task RequireTagCatalogReadyAsync(
        KanbanDbContext db,
        int workspaceId,
        CancellationToken cancellationToken)
    {
        var state = await db.TagCatalogStates.AsNoTracking().Where(row => row.WorkspaceId == workspaceId)
            .Select(row => new { row.Status, row.WorkflowVersion }).SingleOrDefaultAsync(cancellationToken);

        if (state is { Status: "ready", WorkflowVersion: 1 })
        {
            return;
        }

        throw new CollectionPageException(state?.Status == "attention" ? "paging_catalog_attention" : "paging_catalog_preparing",
                    state?.Status == "attention" ? "The tag catalog requires review before it can be read. Existing data is preserved."
                        : "The tag catalog is being prepared. Retry after the indicated delay.");
    }
}
