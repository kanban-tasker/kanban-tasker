using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<TaskMetadataDto> GetTaskMetadataAsync(int workspaceId, int taskId,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<TaskMetadataDto>($"api/v1/workspaces/{workspaceId}/tasks/{taskId}/metadata",
            cancellationToken, accountAccessToken: accountAccessToken)
        ?? throw new InvalidDataException("The task metadata response is empty.");
}
