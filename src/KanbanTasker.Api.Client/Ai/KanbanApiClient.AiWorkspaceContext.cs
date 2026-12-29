using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<AiWorkspaceContextDto> GetAiWorkspaceContextAsync(int workspaceId, AiWorkspaceContextQuery query,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        var parameters = BuildQuery(new Dictionary<string, object?>
        {
            ["profile"] = query.Profile, ["boardId"] = query.BoardId, ["timeZoneId"] = query.TimeZoneId
        });
        return await GetJsonAsync<AiWorkspaceContextDto>($"api/v1/workspaces/{workspaceId}/ai/workspace-context{parameters}",
            cancellationToken, accountAccessToken: accountAccessToken) ?? throw new InvalidDataException("The workspace context response is empty.");
    }
}
