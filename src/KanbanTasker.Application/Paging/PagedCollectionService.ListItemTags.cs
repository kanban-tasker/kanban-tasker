using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Paging;

public sealed partial class PagedCollectionService
{
    public async Task<PageDto<ListTagGroupSummaryDto>> GetListItemTagGroupsAsync(
        int accountId,
        int workspaceId,
        int listId,
        TaskListItemSearchOptions filters,
        PageRequest page,
        CancellationToken cancellationToken,
        string? beforeGroupHandle = null,
        string? anchorGroupHandle = null)
    {
        RequireResourceId(listId);
        NormalizeTagGroupFilters(filters);

        if (beforeGroupHandle is not null && anchorGroupHandle is not null)
        {
            throw new CollectionPageException("paging_request_invalid", "Choose one tag-group seek direction.");
        }

        var handle = beforeGroupHandle ?? anchorGroupHandle;
        var seek = handle is null ? null : ReadTagGroupHandle(accountId, workspaceId, listId, filters, handle);
        var identity = seek is null ? null : TagGroupIdentity(seek);
        var backward = beforeGroupHandle is not null;
        var query = TagGroupSeekQuery(listId, filters, identity, backward);
        ListItemTagGroupTotals? totals = null;

        var result = await ReadAsync(accountId, workspaceId, "list-item-tag-groups", query, page,
            async read =>
            {
                var groups = await repository.ReadListItemTagGroupsAsync(
                    BindTagGroupVersion(read, seek?.Version), listId, filters, cancellationToken,
                    backward ? identity : null, backward ? null : identity);
                totals = groups.Totals;
                return groups.Page;
            });

        var binding = TagGroupBinding(accountId, workspaceId, listId, filters);
        var items = result.Items.Select(group => new ListTagGroupSummaryDto(
            cursorCodec.Protect(new(binding, result.CollectionVersion,
                new(group.Identity.ItemId, ParentId: group.Identity.Ordinal))),
            group.IsUntagged, group.DisplayValue, group.ItemCount)
        {
            GroupKey = TagGroupRowKey(binding, result.CollectionVersion, group.Identity)
        }).ToArray();

        return new(items, result.NextCursor, result.CollectionVersion, result.TotalCount)
        {
            ListTagGroupCounts = totals is null ? null : new(totals.UniqueItemCount, totals.MembershipCount, totals.GroupCount),
            IsAnchoredWindow = seek is not null,
            TagDisplay = result.TagDisplay
        };
    }

    public async Task<PageDto<TaskListItemDto>> GetListItemTagGroupItemsAsync(
        int accountId,
        int workspaceId,
        int listId,
        string groupHandle,
        TaskListItemSearchOptions filters,
        PageRequest page,
        CancellationToken cancellationToken,
        int? anchorItemId = null,
        int? beforeItemId = null)
    {
        RequireResourceId(listId);
        ValidateDiscoverySeek(anchorItemId, beforeItemId);
        NormalizeTagGroupFilters(filters);

        var group = ReadTagGroupHandle(accountId, workspaceId, listId, filters, groupHandle);
        var identity = TagGroupIdentity(group);
        object query = beforeItemId.HasValue
            ? new { listId, filters, group = identity, beforeItemId }
            : anchorItemId.HasValue
                ? new { listId, filters, group = identity, anchorItemId }
                : new { listId, filters, group = identity };

        var result = await ReadAsync(accountId, workspaceId, "list-item-tag-group-items", query, page,
            read => repository.ReadListItemTagGroupItemsAsync(BindTagGroupVersion(read, group.Version),
                listId, identity, filters, cancellationToken, anchorItemId, beforeItemId));

        return result with { IsAnchoredWindow = anchorItemId.HasValue || beforeItemId.HasValue };
    }

    private PageCursorState ReadTagGroupHandle(
        int accountId,
        int workspaceId,
        int listId,
        TaskListItemSearchOptions filters,
        string groupHandle)
    {
        if (string.IsNullOrEmpty(groupHandle) || groupHandle.Length > 4096)
            throw InvalidTagGroupHandle();
        var group = cursorCodec.Unprotect(groupHandle);
        var expected = TagGroupBinding(accountId, workspaceId, listId, filters);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(group.Binding), Encoding.UTF8.GetBytes(expected)) ||
            group.Position.Id > int.MaxValue || group.Position.ParentId is < 0 or >= 1000)
            throw InvalidTagGroupHandle();

        return group;
    }

    private static ListItemTagGroupIdentity TagGroupIdentity(PageCursorState group) =>
        new((int)group.Position.Id, group.Position.ParentId);

    private static CollectionPageRead BindTagGroupVersion(CollectionPageRead read, string? version)
    {
        if (version is null) return read;
        if (read.ExpectedVersion is not null && read.ExpectedVersion != version)
        {
            throw new CollectionPageException("paging_collection_changed", "The tag group changed. Refresh this view.");
        }

        return read with { ExpectedVersion = version };
    }

    private static object TagGroupSeekQuery(
        int listId,
        TaskListItemSearchOptions filters,
        ListItemTagGroupIdentity? identity,
        bool backward) =>
        identity is null
            ? new { listId, filters }
            : backward
                ? new { listId, filters, beforeGroup = identity }
                : new { listId, filters, anchorGroup = identity };

    private static string TagGroupRowKey(string binding, string version, ListItemTagGroupIdentity identity) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { binding, version, identity }))));

    private static void NormalizeTagGroupFilters(TaskListItemSearchOptions filters)
    {
        NormalizeListItemFilters(filters);
        if (filters.Order != TaskListItemPageOrder.Manual)
            throw new CollectionPageException("paging_request_invalid", "Tag groups use manual item ordering.");
    }

    private static string TagGroupBinding(int accountId, int workspaceId, int listId, TaskListItemSearchOptions filters) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            accountId, workspaceId, listId, filters, collection = "list-item-tag-group-handle", version = 1
        }))));

    private static CollectionPageException InvalidTagGroupHandle() =>
        new("paging_cursor_invalid", "The tag group is invalid or expired. Refresh this view.");
}
