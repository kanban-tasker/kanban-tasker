using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public Task<PageDto<TaskTagDto>> GetTagsPageAsync(int workspaceId, string? query, PageRequest page,
        CancellationToken cancellationToken = default, string? accountAccessToken = null,
        int? anchorTagId = null, int? beforeTagId = null) =>
        CatalogPreparationRead.ReadAsync(() => GetPageAsync<TaskTagDto>($"api/v1/workspaces/{workspaceId}/tags", page,
            new() { ["q"] = query, ["anchorTagId"] = anchorTagId, ["beforeTagId"] = beforeTagId }, cancellationToken, accountAccessToken), cancellationToken);

    public Task<TagSelectionDto> GetTagSelectionAsync(int workspaceId, string tags,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        // This POST is exact selection hydration, not a mutation. Recreate its bounded
        // content for each preparation read; never extend this policy to write endpoints.
        CatalogPreparationRead.ReadAsync(() => ReadTagSelectionAsync(workspaceId, tags,
            cancellationToken, accountAccessToken), cancellationToken);

    private async Task<TagSelectionDto> ReadTagSelectionAsync(int workspaceId, string tags,
        CancellationToken cancellationToken, string? accountAccessToken)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post, $"api/v1/workspaces/{workspaceId}/tags/selection",
            JsonContent.Create(new TagSelectionRequestDto(tags)), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<TagSelectionDto>(cancellationToken: cancellationToken)
            ?? throw new InvalidDataException("The selected tags response was empty.");
    }
}
