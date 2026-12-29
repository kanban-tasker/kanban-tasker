using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfPagedCollectionRepository
{
    public async Task<ListItemTagGroupPageResult> ReadListItemTagGroupsAsync(
        CollectionPageRead read,
        int listId,
        TaskListItemSearchOptions options,
        CancellationToken cancellationToken,
        ListItemTagGroupIdentity? beforeGroup = null,
        ListItemTagGroupIdentity? anchorGroup = null)
    {
        ListItemTagGroupTotals? totals = null;

        var result = await ReadAsync(read, async db =>
        {
            var generation = await RequireListItemTagsReadyAsync(db, read.WorkspaceId, listId, cancellationToken);
            RequireManualTagItemOrder(options);

            var items = FilterListItems(db, db.ListItems.AsNoTracking().Where(item =>
                item.ListId == listId && item.List!.WorkspaceId == read.WorkspaceId), options);
            var memberships = FilterListTagMemberships(db, items, listId);
            var collation = PagingTextCollation(db);
            var groups = CanonicalListTagGroups(memberships, collation);

            long? count = null;

            if (read.After is null)
            {
                count = await groups.LongCountAsync(cancellationToken);
                totals = new(await items.LongCountAsync(cancellationToken),
                    await memberships.LongCountAsync(cancellationToken), count.Value);
            }

            var position = read.After is { } after
                ? new ListItemTagGroupIdentity(checked((int)after.Id), after.ParentId)
                : beforeGroup ?? anchorGroup;
            var backward = beforeGroup is not null;

            if (position is not null)
            {
                var anchor = await ReadListTagGroupAnchorAsync(groups, position, cancellationToken);
                groups = SeekListTagGroups(groups, anchor, collation, backward, read.After is null && anchorGroup is not null);
            }

            var ordered = backward
                ? groups.OrderByDescending(group => group.Member.IsUntagged)
                    .ThenByDescending(group => EF.Functions.Collate(group.Member.NormalizedValue, collation))
                : groups.OrderBy(group => group.Member.IsUntagged)
                    .ThenBy(group => EF.Functions.Collate(group.Member.NormalizedValue, collation));
            var rows = await ordered
                .Take(read.PageSize + 1)
                .Select(group => new ListItemTagGroup(new(group.Member.ItemId, group.Member.Ordinal), group.Member.IsUntagged,
                    group.Member.Value, group.ItemCount))
                .ToListAsync(cancellationToken);
            await RequireListTagGenerationAsync(db, listId, generation, cancellationToken);

            var sliced = Slice(rows, read.PageSize, group => new(group.Identity.ItemId, ParentId: group.Identity.Ordinal), count);

            return backward ? ReverseDiscoverySlice(sliced) : sliced;
        }, cancellationToken);

        return new(result, totals);
    }

    public Task<CollectionPageResult<TaskListItemDto>> ReadListItemTagGroupItemsAsync(
        CollectionPageRead read,
        int listId,
        ListItemTagGroupIdentity group,
        TaskListItemSearchOptions options,
        CancellationToken cancellationToken,
        int? anchorItemId = null,
        int? beforeItemId = null) =>
        ReadAsync(read, async db =>
        {
            var generation = await RequireListItemTagsReadyAsync(db, read.WorkspaceId, listId, cancellationToken);
            RequireManualTagItemOrder(options);
            // Even the first item page belongs to the revision of its protected
            // group handle, rather than reinterpreting a changed representative.
            if (string.IsNullOrEmpty(read.ExpectedVersion))
            {
                throw Changed();
            }

            var items = FilterListItems(db, db.ListItems.AsNoTracking().Where(item =>
                            item.ListId == listId && item.List!.WorkspaceId == read.WorkspaceId), options);
            var memberships = FilterListTagMemberships(db, items, listId);
            var collation = PagingTextCollation(db);
            var anchor = await ReadListTagGroupAnchorAsync(CanonicalListTagGroups(memberships, collation), group, cancellationToken);
            items = items.Where(item => memberships.Any(member => member.ItemId == item.Id && member.KeyHash == anchor.KeyHash &&
                member.IsUntagged == anchor.IsUntagged &&
                EF.Functions.Collate(member.NormalizedValue, collation) == anchor.NormalizedValue));

            var count = read.After is null ? await items.LongCountAsync(cancellationToken) : (long?)null;

            var position = read.After;

            if (position is null && (anchorItemId ?? beforeItemId) is { } anchorId)
            {
                var itemAnchor = await items.Where(item => item.Id == anchorId)
                    .Select(item => new { item.Id, item.SortOrder }).SingleOrDefaultAsync(cancellationToken)
                    ?? throw MissingChildAnchor();
                position = new(itemAnchor.Id, Order: itemAnchor.SortOrder);
            }

            var backward = beforeItemId.HasValue;
            var inclusive = read.After is null && anchorItemId.HasValue;
            var rows = await OrderManualListItems(items, position, backward, inclusive)
                .Take(read.PageSize + 1).ToListAsync(cancellationToken);
            await RequireListTagGenerationAsync(db, listId, generation, cancellationToken);

            var sliced = Slice(rows.Select(item => item.ToDto()).ToList(), read.PageSize,
                item => new(item.Id, Order: item.SortOrder), count);

            return backward ? ReverseDiscoverySlice(sliced) : sliced;
        }, cancellationToken);

    private static IQueryable<ListTagGroupReadRow> SeekListTagGroups(
        IQueryable<ListTagGroupReadRow> groups,
        ListItemTagMembershipEntity anchor,
        string collation,
        bool backward,
        bool inclusive)
    {
        // Untagged is always last; named groups compare the full invariant-folded value.
        if (anchor.IsUntagged)
        {
            if (backward) return groups.Where(group => !group.Member.IsUntagged);

            return inclusive ? groups.Where(group => group.Member.IsUntagged) : groups.Where(_ => false);
        }

        return backward
            ? groups.Where(group => !group.Member.IsUntagged &&
                string.Compare(EF.Functions.Collate(group.Member.NormalizedValue, collation), anchor.NormalizedValue) < 0)
            : groups.Where(group => group.Member.IsUntagged ||
                string.Compare(EF.Functions.Collate(group.Member.NormalizedValue, collation), anchor.NormalizedValue) > 0 ||
                inclusive && EF.Functions.Collate(group.Member.NormalizedValue, collation) == anchor.NormalizedValue);
    }

    private static IQueryable<ListItemTagMembershipEntity> FilterListTagMemberships(
        KanbanDbContext db,
        IQueryable<TaskListItemEntity> items,
        int listId) =>
        db.ListItemTagMemberships.AsNoTracking().Where(member => member.ListId == listId &&
            items.Any(item => item.Id == member.ItemId && item.ListId == member.ListId));

    private static IQueryable<ListTagGroupReadRow> CanonicalListTagGroups(
        IQueryable<ListItemTagMembershipEntity> memberships, string collation)
    {
        // Each source item contributes at most one membership to a folded group.
        // Aggregate once in SQL instead of repeatedly evaluating a correlated
        // canonical-member/count query for every source membership.
        var aggregates = memberships.GroupBy(member => new
        {
            member.KeyHash,
            member.IsUntagged,
            NormalizedValue = EF.Functions.Collate(member.NormalizedValue, collation)
        }).Select(group => new
        {
            group.Key.KeyHash,
            group.Key.IsUntagged,
            group.Key.NormalizedValue,
            FirstItemId = group.Min(member => member.ItemId),
            ItemCount = group.LongCount()
        });

        return from aggregate in aggregates
               join member in memberships on aggregate.FirstItemId equals member.ItemId
               where member.KeyHash == aggregate.KeyHash && member.IsUntagged == aggregate.IsUntagged &&
                   EF.Functions.Collate(member.NormalizedValue, collation) == aggregate.NormalizedValue
               select new ListTagGroupReadRow { Member = member, ItemCount = aggregate.ItemCount };
    }

    private sealed class ListTagGroupReadRow
    {
        public required ListItemTagMembershipEntity Member
        {
            get; init;
        }
        public long ItemCount
        {
            get; init;
        }
    }

    private static async Task<ListItemTagMembershipEntity> ReadListTagGroupAnchorAsync(
        IQueryable<ListTagGroupReadRow> groups,
        ListItemTagGroupIdentity identity,
        CancellationToken cancellationToken) =>
        await groups.Where(group => group.Member.ItemId == identity.ItemId && group.Member.Ordinal == identity.Ordinal)
            .Select(group => group.Member).SingleOrDefaultAsync(cancellationToken) ?? throw Changed();

    private static async Task<long> RequireListItemTagsReadyAsync(
        KanbanDbContext db,
        int workspaceId,
        int listId,
        CancellationToken cancellationToken)
    {
        RequireChild(await db.Lists.AnyAsync(list => list.Id == listId && list.WorkspaceId == workspaceId, cancellationToken));
        var state = await db.ListItemTagProjectionStates.AsNoTracking().SingleOrDefaultAsync(state => state.ListId == listId,
            cancellationToken);

        if (state?.Status == "attention")
        {
            throw new CollectionPageException("paging_projection_attention", "This collection requires operator attention before it can be grouped.");
        }

        if (state is null || state.WorkflowVersion != 1 || state.Status != "ready" || state.CompletedVersion != state.InvalidationVersion)
        {
            throw new CollectionPageException("paging_projection_preparing", "This collection is being prepared. Try again shortly.");
        }

        return state.InvalidationVersion;
    }

    private static async Task RequireListTagGenerationAsync(
        KanbanDbContext db,
        int listId,
        long generation,
        CancellationToken cancellationToken)
    {
        if (!await db.ListItemTagProjectionStates.AsNoTracking().AnyAsync(state => state.ListId == listId &&
                state.WorkflowVersion == 1 && state.Status == "ready" && state.InvalidationVersion == generation &&
                state.CompletedVersion == generation, cancellationToken))
        {
            throw Changed();
        }
    }

    private static void RequireManualTagItemOrder(TaskListItemSearchOptions options)
    {
        if (options.Order != TaskListItemPageOrder.Manual)
        {
            throw new CollectionPageException("paging_invalid_query", "Tag groups support manual item ordering only.");
        }
    }
}
