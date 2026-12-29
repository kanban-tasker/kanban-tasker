using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<TaskStepPositionResultDto> MoveTaskStepAsync(int workspaceId, int taskId, int stepId,
        TaskStepPositionRequestDto request, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post,
            $"api/v1/workspaces/{workspaceId}/tasks/{taskId}/steps/{stepId}/position",
            JsonContent.Create(request), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<TaskStepPositionResultDto>(JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("The checklist position response is empty.");
    }
}
