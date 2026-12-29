using System.Net;
using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public Task<PageDto<TaskStepDto>> GetTaskStepsPageAsync(int workspaceId, int taskId, PageRequest page,
        CancellationToken cancellationToken = default, string? accountAccessToken = null, int? anchorStepId = null, int? beforeStepId = null) =>
        GetPageAsync<TaskStepDto>($"api/v1/workspaces/{workspaceId}/tasks/{taskId}/steps", page,
            new() { ["anchorStepId"] = anchorStepId?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["beforeStepId"] = beforeStepId?.ToString(System.Globalization.CultureInfo.InvariantCulture) }, cancellationToken, accountAccessToken);

    public Task<PageDto<TaskNoteVersionDto>> GetTaskNotesPageAsync(int workspaceId, int taskId, PageRequest page,
        CancellationToken cancellationToken = default, string? accountAccessToken = null, int? anchorNoteVersionId = null, int? beforeNoteVersionId = null) =>
        GetPageAsync<TaskNoteVersionDto>($"api/v1/workspaces/{workspaceId}/tasks/{taskId}/notes", page,
            new() { ["anchorNoteVersionId"] = anchorNoteVersionId?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["beforeNoteVersionId"] = beforeNoteVersionId?.ToString(System.Globalization.CultureInfo.InvariantCulture) }, cancellationToken, accountAccessToken);

    public Task<PageDto<TaskAttachmentDto>> GetTaskAttachmentsPageAsync(int workspaceId, int taskId, PageRequest page,
        CancellationToken cancellationToken = default, string? accountAccessToken = null, int? anchorAttachmentId = null, int? beforeAttachmentId = null) =>
        GetPageAsync<TaskAttachmentDto>($"api/v1/workspaces/{workspaceId}/tasks/{taskId}/attachments", page,
            new() { ["anchorAttachmentId"] = anchorAttachmentId, ["beforeAttachmentId"] = beforeAttachmentId }, cancellationToken, accountAccessToken);

    public async Task<TaskListItemDto> MoveListItemAsync(int workspaceId, int listId, int itemId, MoveListItemRequestDto request,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post,
            $"api/v1/workspaces/{workspaceId}/lists/{listId}/items/{itemId}/position", JsonContent.Create(request), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<TaskListItemDto>(JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("The list item position response is empty.");
    }

    public async Task<BoardMetadataDto> GetBoardMetadataAsync(int workspaceId, int boardId, CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<BoardMetadataDto>($"api/v1/workspaces/{workspaceId}/boards/{boardId}/metadata", cancellationToken, accountAccessToken: accountAccessToken)
        ?? throw new InvalidDataException("The board metadata response is empty.");

    public async Task<TaskListMetadataDto> GetListMetadataAsync(int workspaceId, int listId, CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<TaskListMetadataDto>($"api/v1/workspaces/{workspaceId}/lists/{listId}/metadata", cancellationToken, accountAccessToken: accountAccessToken)
        ?? throw new InvalidDataException("The list metadata response is empty.");

    /// <summary>Only an absent capability endpoint indicates an older backend.</summary>
    private async Task<PagingCapabilitiesDto?> FetchPagingCapabilitiesAsync(CancellationToken cancellationToken, string? accountAccessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/paging/capabilities");
        if (accountAccessToken is not null)
        {
            request.Options.Set(ApiRequestOptions.PinnedAccessToken, accountAccessToken);
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accountAccessToken);
        }

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            return null;
        }

        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<PagingCapabilitiesDto>(JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("The paging capability response is empty.");
    }

    public Task<PageDto<WorkspaceDto>> GetWorkspacesPageAsync(
        PageRequest page,
        bool includeArchived = false,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null,
        DiscoveryPageFilters? filters = null,
        int? anchorWorkspaceId = null, int? beforeWorkspaceId = null) =>
        GetPageAsync<WorkspaceDto>("api/v1/workspaces", page,
            WorkspaceCollectionQuery(includeArchived, filters, anchorWorkspaceId, beforeWorkspaceId), cancellationToken, accountAccessToken);

    public Task<PageDto<BoardSummaryDto>> GetBoardsPageAsync(
        int workspaceId,
        PageRequest page,
        bool includeArchived = false,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null,
        DiscoveryPageFilters? filters = null,
        int? anchorBoardId = null, bool includeMetadata = false, int? beforeBoardId = null) =>
        GetPageAsync<BoardSummaryDto>($"api/v1/workspaces/{workspaceId}/boards", page,
            BoardCollectionQuery(includeArchived, filters, anchorBoardId, includeMetadata, beforeBoardId), cancellationToken, accountAccessToken);

    public Task<PageDto<TaskListSummaryDto>> GetListsPageAsync(
        int workspaceId,
        PageRequest page,
        bool includeArchived = false,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null,
        DiscoveryPageFilters? filters = null,
        int? anchorListId = null, bool includeMetadata = false, int? beforeListId = null) =>
        GetPageAsync<TaskListSummaryDto>($"api/v1/workspaces/{workspaceId}/lists", page,
            ListCollectionQuery(includeArchived, filters, anchorListId, includeMetadata, beforeListId), cancellationToken, accountAccessToken);

    public Task<PageDto<TaskSummaryDto>> GetTasksPageAsync(
        int workspaceId,
        TaskSearchOptions options,
        PageRequest page,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null, bool includeMetadata = false) =>
        GetPageAsync<TaskSummaryDto>($"api/v1/workspaces/{workspaceId}/tasks", page,
            new()
            {
                ["query"] = options.Query,
                ["boardId"] = options.BoardId,
                ["column"] = options.Column,
                ["columnGroup"] = options.ColumnGroup,
                ["effectiveColumnId"] = options.EffectiveColumnId?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["priority"] = options.Priority,
                ["includeArchived"] = options.IncludeArchived,
                ["archive"] = options.Archive,
                ["sort"] = options.Sort,
                ["timeZoneId"] = options.TimeZoneId,
                ["anchorTaskId"] = options.AnchorTaskId,
                ["beforeTaskId"] = options.BeforeTaskId,
                ["includeMetadata"] = includeMetadata ? true : null,
                ["from"] = options.From?.ToString("O"),
                ["to"] = options.To?.ToString("O")
            }, cancellationToken, accountAccessToken);

    public Task<PageDto<AiConversationSummaryDto>> GetAiConversationsPageAsync(
        int workspaceId,
        PageRequest page,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null, long? anchorConversationId = null, long? beforeConversationId = null) =>
        GetPageAsync<AiConversationSummaryDto>($"api/v1/workspaces/{workspaceId}/ai/conversations", page,
            new()
            {
                ["anchorConversationId"] = anchorConversationId?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["beforeConversationId"] = beforeConversationId?.ToString(System.Globalization.CultureInfo.InvariantCulture)
            }, cancellationToken, accountAccessToken);

    private async Task<PageDto<T>> GetPageAsync<T>(
        string path,
        PageRequest page,
        Dictionary<string, object?> filters,
        CancellationToken cancellationToken,
        string? accountAccessToken)
    {
        filters["pageSize"] = page.PageSize;
        filters["cursor"] = page.Cursor;
        var result = await GetJsonAsync<PageDto<T>>($"{path}{BuildQuery(filters)}", cancellationToken, accountAccessToken: accountAccessToken)
            ?? throw new InvalidDataException("The collection page response is empty.");
        return TagDisplayHydration.Apply(result);
    }

    public Task<PageDto<TaskListItemDto>> GetListItemsPageAsync(
        int workspaceId,
        int listId,
        TaskListItemSearchOptions options,
        PageRequest page,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null, int? anchorItemId = null, int? beforeItemId = null) =>
        GetPageAsync<TaskListItemDto>($"api/v1/workspaces/{workspaceId}/lists/{listId}/items", page, new()
        {
            ["anchorItemId"] = anchorItemId?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["beforeItemId"] = beforeItemId?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["query"] = options.Query,
            ["includeArchived"] = options.IncludeArchived,
            ["includeCompleted"] = options.IncludeCompleted,
            ["dueTodayFrom"] = options.DueTodayFrom?.ToString("O"),
            ["dueTodayTo"] = options.DueTodayTo?.ToString("O"),
            ["order"] = options.Order == TaskListItemPageOrder.Manual ? null : options.Order.ToString(),
            ["searchScope"] = options.SearchScope == TaskListItemSearchScope.All ? null : options.SearchScope.ToString(),
            ["completion"] = options.Completion?.ToString(),
            ["duePresence"] = options.DuePresence == TaskListItemDuePresence.Any ? null : options.DuePresence.ToString(),
            ["exclusiveBefore"] = options.ExclusiveBefore?.ToString("O"),
            ["from"] = options.From?.ToString("O"),
            ["to"] = options.To?.ToString("O")
        }, cancellationToken, accountAccessToken);

    public Task<PageDto<TaskActivityEntryDto>> GetTaskActivityPageAsync(
        int workspaceId,
        int taskId,
        PageRequest page,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null, int? anchorActivityId = null, int? beforeActivityId = null) =>
        GetPageAsync<TaskActivityEntryDto>($"api/v1/workspaces/{workspaceId}/tasks/{taskId}/activity", page,
            new()
            {
                ["anchorActivityId"] = anchorActivityId?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["beforeActivityId"] = beforeActivityId?.ToString(System.Globalization.CultureInfo.InvariantCulture)
            }, cancellationToken, accountAccessToken);

    public Task<PageDto<AiConversationMessageDto>> GetAiMessagesPageAsync(
        int workspaceId,
        long conversationId,
        PageRequest page,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null, long? anchorMessageId = null, long? beforeMessageId = null) =>
        GetPageAsync<AiConversationMessageDto>($"api/v1/workspaces/{workspaceId}/ai/conversations/{conversationId}/messages", page,
            new()
            {
                ["anchorMessageId"] = anchorMessageId?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["beforeMessageId"] = beforeMessageId?.ToString(System.Globalization.CultureInfo.InvariantCulture)
            }, cancellationToken, accountAccessToken);

    public Task<PageDto<AiConversationActionDto>> GetAiPendingActionsPageAsync(int workspaceId, long conversationId,
        PageRequest page, AiActionPageFilters? filters = null, CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        GetPageAsync<AiConversationActionDto>($"api/v1/workspaces/{workspaceId}/ai/conversations/{conversationId}/pending-actions", page,
            new()
            {
                ["status"] = filters?.Status ?? "recoverable",
                ["autoAppliedOnly"] = filters?.AutoAppliedOnly ?? true,
                ["anchorActionId"] = filters?.AnchorActionId?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["beforeActionId"] = filters?.BeforeActionId?.ToString(System.Globalization.CultureInfo.InvariantCulture)
            }, cancellationToken, accountAccessToken);

    public async Task<AiConversationSummaryDto> GetAiConversationSummaryAsync(int workspaceId, long conversationId, CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<AiConversationSummaryDto>($"api/v1/workspaces/{workspaceId}/ai/conversations/{conversationId}/summary", cancellationToken, accountAccessToken: accountAccessToken)
        ?? throw new InvalidDataException("The conversation summary response is empty.");

    public async Task<AiConversationContextDto> GetAiConversationContextAsync(int workspaceId, long conversationId, CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<AiConversationContextDto>($"api/v1/workspaces/{workspaceId}/ai/conversations/{conversationId}/context", cancellationToken, accountAccessToken: accountAccessToken)
        ?? throw new InvalidDataException("The conversation context response is empty.");

    private static Dictionary<string, object?> DiscoveryAnchorQuery(bool includeArchived, DiscoveryPageFilters? filters, string anchorName, int? anchorId)
    {
        var query = DiscoveryQuery(includeArchived, filters);
        query[anchorName] = anchorId;
        return query;
    }

    private static Dictionary<string, object?> WorkspaceCollectionQuery(bool includeArchived, DiscoveryPageFilters? filters, int? anchorWorkspaceId, int? beforeWorkspaceId)
    {
        var query = DiscoveryAnchorQuery(includeArchived, filters, "anchorWorkspaceId", anchorWorkspaceId);
        query["beforeWorkspaceId"] = beforeWorkspaceId;
        return query;
    }

    private static Dictionary<string, object?> BoardCollectionQuery(bool includeArchived, DiscoveryPageFilters? filters, int? anchorBoardId, bool includeMetadata, int? beforeBoardId)
    {
        var query = DiscoveryAnchorQuery(includeArchived, filters, "anchorBoardId", anchorBoardId);
        query["beforeBoardId"] = beforeBoardId;
        query["includeMetadata"] = includeMetadata ? true : null;
        return query;
    }

    private static Dictionary<string, object?> ListCollectionQuery(bool includeArchived, DiscoveryPageFilters? filters, int? anchorListId, bool includeMetadata, int? beforeListId)
    {
        var query = DiscoveryAnchorQuery(includeArchived, filters, "anchorListId", anchorListId);
        query["beforeListId"] = beforeListId;
        query["includeMetadata"] = includeMetadata ? true : null;
        return query;
    }

    private static Dictionary<string, object?> DiscoveryQuery(bool includeArchived, DiscoveryPageFilters? filters) => new()
    {
        ["includeArchived"] = includeArchived,
        ["query"] = filters?.Query,
        ["archive"] = filters?.Archive
    };
}
