using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Application.Paging;

public sealed partial class PagedCollectionService(IPagedCollectionRepository repository, IPageCursorCodec cursorCodec)
{
    public Task<BoardMetadataDto> GetBoardMetadataAsync(int accountId, int workspaceId, int boardId, CancellationToken cancellationToken) =>
        repository.ReadBoardMetadataAsync(accountId, workspaceId, boardId, cancellationToken);

    public Task<TaskListMetadataDto> GetListMetadataAsync(int accountId, int workspaceId, int listId, CancellationToken cancellationToken) =>
        repository.ReadListMetadataAsync(accountId, workspaceId, listId, cancellationToken);

    public async Task<PageDto<AiConversationSummaryDto>> GetConversationsAsync(int accountId, int workspaceId, PageRequest page,
        CancellationToken cancellationToken, long? anchorConversationId = null, long? beforeConversationId = null)
    {
        ValidateAiSeek(anchorConversationId, beforeConversationId);
        object query = beforeConversationId.HasValue ? new { beforeConversationId }
            : anchorConversationId.HasValue ? new { anchorConversationId } : true;
        var result = await ReadAsync(accountId, workspaceId, "ai-conversations", query, page,
            read => repository.ReadConversationsAsync(read, cancellationToken, anchorConversationId, beforeConversationId));
        return result with { IsAnchoredWindow = anchorConversationId.HasValue || beforeConversationId.HasValue };
    }

    public async Task<PageDto<WorkspaceDto>> GetWorkspacesAsync(int accountId, PageRequest page, bool includeArchived, CancellationToken cancellationToken, DiscoveryPageFilters? filters = null, int? anchorWorkspaceId = null, int? beforeWorkspaceId = null, bool ownerOnly = false)
    {
        filters = NormalizeDiscovery(filters, includeArchived);
        ValidateDiscoverySeek(anchorWorkspaceId, beforeWorkspaceId);
        object query = beforeWorkspaceId.HasValue ? new { filters, beforeWorkspaceId }
            : anchorWorkspaceId.HasValue ? new { filters, anchorWorkspaceId } : filters;
        var result = await ReadAsync(accountId, 0, ownerOnly ? "export-workspaces" : "workspaces", query, page,
            read => repository.ReadWorkspacesAsync(read, includeArchived, cancellationToken, filters, anchorWorkspaceId, beforeWorkspaceId, ownerOnly));
        return result with { IsAnchoredWindow = anchorWorkspaceId.HasValue || beforeWorkspaceId.HasValue };
    }

    public async Task<PageDto<BoardSummaryDto>> GetBoardsAsync(int accountId, int workspaceId, PageRequest page, bool includeArchived, CancellationToken cancellationToken, DiscoveryPageFilters? filters = null, int? anchorBoardId = null, bool includeMetadata = false, int? beforeBoardId = null)
    {
        filters = NormalizeDiscovery(filters, includeArchived);
        ValidateDiscoverySeek(anchorBoardId, beforeBoardId);
        object query = beforeBoardId.HasValue ? new { filters, beforeBoardId, includeMetadata } : new { filters, anchorBoardId, includeMetadata };
        var result = await ReadAsync(accountId, workspaceId, "boards", query, page,
            read => repository.ReadBoardsAsync(read, includeArchived, cancellationToken, filters, anchorBoardId, includeMetadata, beforeBoardId));
        return result with { IsAnchoredWindow = anchorBoardId.HasValue || beforeBoardId.HasValue };
    }

    public async Task<PageDto<TaskListSummaryDto>> GetListsAsync(int accountId, int workspaceId, PageRequest page, bool includeArchived, CancellationToken cancellationToken, DiscoveryPageFilters? filters = null, int? anchorListId = null, bool includeMetadata = false, int? beforeListId = null)
    {
        filters = NormalizeDiscovery(filters, includeArchived);
        ValidateDiscoverySeek(anchorListId, beforeListId);
        object query = beforeListId.HasValue ? new { filters, beforeListId, includeMetadata } : new { filters, anchorListId, includeMetadata };
        var result = await ReadAsync(accountId, workspaceId, "lists", query, page,
            read => repository.ReadListsAsync(read, includeArchived, cancellationToken, filters, anchorListId, includeMetadata, beforeListId));
        return result with { IsAnchoredWindow = anchorListId.HasValue || beforeListId.HasValue };
    }

    private static void ValidateDiscoverySeek(int? anchorId, int? beforeId)
    {
        if (anchorId.HasValue) RequireResourceId(anchorId.Value);
        if (beforeId.HasValue) RequireResourceId(beforeId.Value);
        if (anchorId.HasValue && beforeId.HasValue)
            throw new CollectionPageException("paging_request_invalid", "Choose one discovery seek direction.");
    }

    public async Task<PageDto<TaskSummaryDto>> GetTasksAsync(int accountId, int workspaceId, PageRequest page, TaskSearchOptions options, CancellationToken cancellationToken, bool includeMetadata = false)
    {
        ValidateTaskFilters(options);
        var result = await ReadAsync(accountId, workspaceId, "tasks", new { options, includeMetadata }, page,
            read => repository.ReadTasksAsync(read, options, cancellationToken, includeMetadata));
        return result with { IsAnchoredWindow = options.AnchorTaskId.HasValue || options.BeforeTaskId.HasValue };
    }

    private async Task<PageDto<T>> ReadAsync<T>(
        int accountId,
        int workspaceId,
        string collection,
        object filters,
        PageRequest page,
        Func<CollectionPageRead, Task<CollectionPageResult<T>>> read)
    {
        if (page.PageSize is < 1 or > 100 || page.Cursor?.Length > 4096 || accountId <= 0 || workspaceId < 0)
        {
            throw new CollectionPageException("paging_request_invalid", "The page request is invalid.");
        }

        var binding = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new { accountId, workspaceId, collection, page.PageSize, filters, version = 1 }))));
        PageCursorState? cursor = null;
        if (!string.IsNullOrEmpty(page.Cursor))
        {
            cursor = cursorCodec.Unprotect(page.Cursor);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(binding), Encoding.UTF8.GetBytes(cursor.Binding)))
            {
                throw new CollectionPageException("paging_cursor_invalid", "The page cursor does not match this request.");
            }
        }

        var result = await read(new(accountId, workspaceId, page.PageSize, cursor?.Version, cursor?.Position));
        var next = result.Next is null ? null : cursorCodec.Protect(new(binding, result.Version, result.Next));
        return new(result.Items, next, result.Version, result.TotalCount, result.Counts, result.ItemCounts,
            filters is TaskSearchOptions { AnchorTaskId: not null }, StepCounts: result.StepCounts)
        {
            BoardColumnCounts = result.BoardColumnCounts,
            ListCardCounts = result.ListCardCounts,
            TagDisplay = result.TagDisplay
        };
    }

    private static DiscoveryPageFilters NormalizeDiscovery(DiscoveryPageFilters? filters, bool includeArchived)
    {
        var query = filters?.Query?.Trim() ?? string.Empty;
        var archive = filters?.Archive?.Trim().ToLowerInvariant() ?? (includeArchived ? "all" : "active");
        if (query.Length > 500 || archive is not ("active" or "archived" or "all"))
            throw new CollectionPageException("paging_request_invalid", "The discovery filters are invalid.");
        return new() { Query = query, Archive = archive };
    }

    private static void ValidateTaskFilters(TaskSearchOptions options)
    {
        options.Query = options.Query?.Trim() ?? string.Empty;
        options.Column = options.Column?.Trim() ?? string.Empty;
        options.Priority = options.Priority?.Trim() ?? string.Empty;
        options.Sort = string.IsNullOrWhiteSpace(options.Sort) ? "manual" : options.Sort.Trim().ToLowerInvariant();
        options.Archive = options.Archive?.Trim().ToLowerInvariant() ?? (options.IncludeArchived ? "all" : "active");
        options.TimeZoneId = NormalizeTimeZone(options.TimeZoneId, options.Sort == "due-date");
        if (options.Query.Length > 500 || options.Column.Length > 200 || options.Priority.Length > 100 ||
            (options.ColumnGroup is not null && (options.ColumnGroup.Length is 0 or > 200 || options.BoardId is not > 0 || options.Column.Length > 0)) ||
            (options.EffectiveColumnId.HasValue && (options.EffectiveColumnId <= 0 || options.BoardId is not > 0 || options.Column.Length > 0 || options.ColumnGroup is not null)) ||
            options.BoardId is <= 0 || options.AnchorTaskId is <= 0 || options.BeforeTaskId is <= 0 ||
            (options.BeforeTaskId.HasValue && options.AnchorTaskId.HasValue) ||
            (options.From.HasValue && options.To.HasValue && options.From > options.To) ||
            options.Sort is not ("manual" or "priority" or "due-date" or "title") ||
            options.Archive is not ("active" or "archived" or "all"))
        {
            throw new CollectionPageException("paging_request_invalid", "The task filters are invalid.");
        }

        options.Query = options.Query.Trim();
        options.From = options.From?.ToUniversalTime();
        options.To = options.To?.ToUniversalTime();
    }

    private static string? NormalizeTimeZone(string? value, bool required)
    {
        if (!required) return null;
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128)
            throw new CollectionPageException("paging_request_invalid", "Due-date ordering requires a valid timeZoneId.");
        try
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(value.Trim());
            if (zone.Id == "UTC") return "UTC";
            return TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id;
        }
        catch (TimeZoneNotFoundException)
        {
            throw new CollectionPageException("paging_request_invalid", "The timeZoneId is not supported.");
        }
        catch (InvalidTimeZoneException)
        {
            throw new CollectionPageException("paging_request_invalid", "The timeZoneId is not supported.");
        }
    }
}
