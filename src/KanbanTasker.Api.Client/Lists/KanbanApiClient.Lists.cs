using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<IReadOnlyList<TaskListDto>> GetListsAsync(int workspaceId, CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        var catalog = await ReadCompleteCollectionAsync(page => GetListsPageAsync(workspaceId, page,
            includeArchived: true, cancellationToken: cancellationToken, accountAccessToken: accountAccessToken,
            includeMetadata: true), cancellationToken);
        if (catalog.Select(item => item.Id).Distinct().Count() != catalog.Count)
            throw new InvalidDataException("List metadata contains duplicate identities.");
        return catalog.Select(item => RequireFullListMetadata(item, workspaceId)).ToArray();
    }

    private static TaskListDto RequireFullListMetadata(TaskListSummaryDto item, int workspaceId)
    {
        var full = item.Metadata;
        if (full is null || full.Notes is null || item.Id <= 0 || item.Id != full.Id || item.WorkspaceId != workspaceId
            || full.WorkspaceId != workspaceId || item.Name != full.Name || item.CreatedAt != full.CreatedAt
            || item.UpdatedAt != full.UpdatedAt || item.ArchivedAt != full.ArchivedAt || item.ColorHex != full.ColorHex
            || item.IconKey != full.IconKey || item.SortOrder != full.SortOrder)
            throw new InvalidDataException("Complete list metadata does not match its collection item.");
        return new()
        {
            Id = full.Id,
            WorkspaceId = full.WorkspaceId,
            Name = full.Name,
            Notes = full.Notes,
            ColorHex = full.ColorHex,
            IconKey = full.IconKey,
            SortOrder = full.SortOrder,
            CreatedAt = full.CreatedAt,
            UpdatedAt = full.UpdatedAt,
            ArchivedAt = full.ArchivedAt
        };
    }

    public async Task<TaskListDto?> GetListAsync(int listId, CancellationToken cancellationToken = default) =>
        await GetJsonAsync<TaskListDto>(
            $"api/v1/lists/{listId}",
            cancellationToken,
            suppressUnavailableException: true);

    public async Task<TaskListDto?> GetListAsync(int workspaceId, int listId, CancellationToken cancellationToken = default) =>
        await GetJsonAsync<TaskListDto>(
            $"api/v1/workspaces/{workspaceId}/lists/{listId}",
            cancellationToken,
            suppressUnavailableException: true);

    public async Task<TaskListDto> SaveListAsync(TaskListDto list, CancellationToken cancellationToken = default)
    {
        var response = list.Id == 0
            ? await httpClient.PostAsJsonAsync("api/v1/lists", list, cancellationToken)
            : await httpClient.PatchAsJsonAsync($"api/v1/lists/{list.Id}", list, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);

        return (await response.Content.ReadFromJsonAsync<TaskListDto>(cancellationToken))!;
    }

    public async Task<TaskListDto> SaveListAsync(int workspaceId, TaskListDto list, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(list.Id == 0 ? HttpMethod.Post : HttpMethod.Patch,
            list.Id == 0 ? $"api/v1/workspaces/{workspaceId}/lists" : $"api/v1/workspaces/{workspaceId}/lists/{list.Id}",
            JsonContent.Create(list), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskListDto>(cancellationToken))!;
    }

    public async Task DeleteListAsync(int listId, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.DeleteAsync($"api/v1/lists/{listId}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeleteListAsync(int workspaceId, int listId, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Delete,
            $"api/v1/workspaces/{workspaceId}/lists/{listId}", null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<TaskListItemDto>> GetListItemsAsync(
        int workspaceId,
        int listId,
        TaskListItemSearchOptions options,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        return await ReadCompleteCollectionAsync(page => GetListItemsPageAsync(
            workspaceId, listId, options, page, cancellationToken, accountAccessToken), cancellationToken);
    }

    public async Task<TaskListItemDto?> GetListItemAsync(int listId, int itemId, CancellationToken cancellationToken = default) =>
        await GetJsonAsync<TaskListItemDto>(
            $"api/v1/lists/{listId}/items/{itemId}",
            cancellationToken,
            suppressUnavailableException: true);

    public async Task<TaskListItemDto?> GetListItemAsync(int workspaceId, int listId, int itemId, CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<TaskListItemDto>(
            $"api/v1/workspaces/{workspaceId}/lists/{listId}/items/{itemId}",
            cancellationToken,
            suppressUnavailableException: accountAccessToken is null, accountAccessToken: accountAccessToken);

    public async Task<TaskListItemDto> SaveListItemAsync(int listId, TaskListItemDto item, CancellationToken cancellationToken = default)
    {
        var response = item.Id == 0
            ? await httpClient.PostAsJsonAsync($"api/v1/lists/{listId}/items", item, cancellationToken)
            : await httpClient.PatchAsJsonAsync($"api/v1/lists/{listId}/items/{item.Id}", item, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskListItemDto>(cancellationToken))!;
    }

    public async Task<TaskListItemDto> SaveListItemAsync(int workspaceId, int listId, TaskListItemDto item, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(item.Id == 0 ? HttpMethod.Post : HttpMethod.Patch,
            $"api/v1/workspaces/{workspaceId}/lists/{listId}/items" + (item.Id == 0 ? "" : $"/{item.Id}"),
            JsonContent.Create(item), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskListItemDto>(cancellationToken))!;
    }

    public async Task DeleteListItemAsync(int listId, int itemId, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.DeleteAsync($"api/v1/lists/{listId}/items/{itemId}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeleteListItemAsync(int workspaceId, int listId, int itemId, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Delete,
            $"api/v1/workspaces/{workspaceId}/lists/{listId}/items/{itemId}", null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<TaskListItemDto> ToggleListItemAsync(int listId, int itemId, bool isCompleted, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync($"api/v1/lists/{listId}/items/{itemId}/toggle", new ToggleListItemRequest(isCompleted), cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskListItemDto>(cancellationToken))!;
    }

    public async Task<TaskListItemDto> ToggleListItemAsync(int workspaceId, int listId, int itemId, bool isCompleted, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post,
            $"api/v1/workspaces/{workspaceId}/lists/{listId}/items/{itemId}/toggle",
            JsonContent.Create(new ToggleListItemRequest(isCompleted)), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskListItemDto>(cancellationToken))!;
    }

    public async Task ReorderListItemsAsync(int listId, IReadOnlyList<int> orderedItemIds, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync($"api/v1/lists/{listId}/items/reorder", new ReorderListItemsRequest(orderedItemIds), cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task ReorderListItemsAsync(int workspaceId, int listId, IReadOnlyList<int> orderedItemIds, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post, $"api/v1/workspaces/{workspaceId}/lists/{listId}/items/reorder",
            JsonContent.Create(new ReorderListItemsRequest(orderedItemIds)), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<TaskDto> ConvertListItemToTaskAsync(
        int listId,
        int itemId,
        int boardId,
        string? columnName,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync(
            $"api/v1/lists/{listId}/items/{itemId}/convert-to-task",
            new ConvertListItemToTaskRequest(boardId, columnName),
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskDto>(cancellationToken))!;
    }

    public async Task<TaskDto> ConvertListItemToTaskAsync(
        int workspaceId,
        int listId,
        int itemId,
        int boardId,
        string? columnName,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post,
            $"api/v1/workspaces/{workspaceId}/lists/{listId}/items/{itemId}/convert-to-task",
            JsonContent.Create(new ConvertListItemToTaskRequest(boardId, columnName)),
            accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskDto>(cancellationToken))!;
    }

    public async Task<TaskListItemDto> ConvertTaskToListItemAsync(int listId, int taskId, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync($"api/v1/lists/{listId}/items/from-task", new ConvertTaskToListItemRequest(taskId), cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskListItemDto>(cancellationToken))!;
    }

    public async Task<TaskListItemDto> ConvertTaskToListItemAsync(int workspaceId, int listId, int taskId, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post,
            $"api/v1/workspaces/{workspaceId}/lists/{listId}/items/from-task",
            JsonContent.Create(new ConvertTaskToListItemRequest(taskId)), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskListItemDto>(cancellationToken))!;
    }
}
