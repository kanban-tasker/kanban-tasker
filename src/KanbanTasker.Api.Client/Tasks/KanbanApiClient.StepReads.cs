using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public partial class KanbanApiClient
{
    public async Task<TaskStepDto> GetStepAsync(int workspaceId, int taskId, int stepId,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Get,
            $"api/v1/workspaces/{workspaceId}/tasks/{taskId}/steps/{stepId}", null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<TaskStepDto>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The checklist entry response was empty.");
    }

    public async Task<TaskStepAppendResultDto> AppendStepAsync(int workspaceId, int taskId, TaskStepAppendRequestDto request,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post,
            $"api/v1/workspaces/{workspaceId}/tasks/{taskId}/steps/append", JsonContent.Create(request), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<TaskStepAppendResultDto>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The appended checklist entry response was empty.");
    }
}
