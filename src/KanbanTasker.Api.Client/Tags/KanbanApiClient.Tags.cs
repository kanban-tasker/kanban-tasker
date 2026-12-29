using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<IReadOnlyList<TaskTagDto>> GetTagsAsync(int workspaceId, CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await ReadCompleteCollectionAsync(page => GetTagsPageAsync(workspaceId, null, page,
            cancellationToken, accountAccessToken), cancellationToken);

    public async Task<TaskTagDto> SaveTagAsync(TaskTagDto tag, CancellationToken cancellationToken = default)
    {
        var response = tag.Id == 0
            ? await httpClient.PostAsJsonAsync("api/v1/tags", tag, cancellationToken)
            : await httpClient.PatchAsJsonAsync($"api/v1/tags/{tag.Id}", tag, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskTagDto>(cancellationToken))!;
    }

    public async Task<TaskTagDto> SaveTagAsync(int workspaceId, TaskTagDto tag, CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        var path = tag.Id == 0 ? $"api/v1/workspaces/{workspaceId}/tags" : $"api/v1/workspaces/{workspaceId}/tags/{tag.Id}";
        using var response = await SendAccountRequestAsync(tag.Id == 0 ? HttpMethod.Post : HttpMethod.Patch,
            path, JsonContent.Create(tag), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskTagDto>(cancellationToken))!;
    }

    public async Task DeleteTagAsync(int tagId, bool removeFromTasks, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.DeleteAsync($"api/v1/tags/{tagId}?removeFromTasks={removeFromTasks}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeleteTagAsync(int workspaceId, int tagId, bool removeFromTasks, CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Delete,
            $"api/v1/workspaces/{workspaceId}/tags/{tagId}?removeFromTasks={removeFromTasks}", null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }
}
