using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public sealed record ListItemTagGroupIdentity(int ItemId, int Ordinal);

public sealed record ListItemTagGroup(
    ListItemTagGroupIdentity Identity,
    bool IsUntagged,
    string DisplayValue,
    long ItemCount);

public sealed record ListItemTagGroupTotals(long UniqueItemCount, long MembershipCount, long GroupCount);

public sealed record ListItemTagGroupPageResult(
    CollectionPageResult<ListItemTagGroup> Page,
    ListItemTagGroupTotals? Totals);

public partial interface IPagedCollectionRepository
{
    Task<ListItemTagGroupPageResult> ReadListItemTagGroupsAsync(CollectionPageRead read,
        int listId, TaskListItemSearchOptions options, CancellationToken cancellationToken,
        ListItemTagGroupIdentity? beforeGroup = null, ListItemTagGroupIdentity? anchorGroup = null);

    Task<CollectionPageResult<TaskListItemDto>> ReadListItemTagGroupItemsAsync(CollectionPageRead read,
        int listId, ListItemTagGroupIdentity group, TaskListItemSearchOptions options,
        CancellationToken cancellationToken, int? anchorItemId = null, int? beforeItemId = null);
}
