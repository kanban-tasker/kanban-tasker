using System.Net;
using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public Task<TaskStepDto> SetStepCompletionAsync(int workspaceId, int taskId, int stepId, bool isComplete,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        SendStepMutationAsync(workspaceId, taskId, stepId, "completion", new TaskStepCompletionRequestDto(isComplete), cancellationToken, accountAccessToken);

    public Task<TaskStepDto> RenameStepAsync(int workspaceId, int taskId, int stepId, string title, string expectedTitle,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        SendStepMutationAsync(workspaceId, taskId, stepId, "title", new TaskStepTitleRequestDto(title, expectedTitle), cancellationToken, accountAccessToken);

    private async Task<TaskStepDto> SendStepMutationAsync<T>(int workspaceId, int taskId, int stepId, string field,
        T request, CancellationToken cancellationToken, string? accountAccessToken)
    {
        var capabilities = await GetPagingCapabilitiesAsync(cancellationToken, accountAccessToken);
        if (capabilities?.Collections.Contains("task-step-field-mutations-v1") != true)
            throw new KanbanApiException(HttpStatusCode.Conflict,
                "Safe checklist updates are unavailable on this server. Update the server before editing steps.",
                "step_field_mutations_unavailable");
        using var response = await SendAccountRequestAsync(HttpMethod.Patch,
            $"api/v1/workspaces/{workspaceId}/tasks/{taskId}/steps/{stepId}/{field}",
            JsonContent.Create(request), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var saved = await response.Content.ReadFromJsonAsync<TaskStepDto>(JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("The checklist response is empty.");
        if (saved.Id != stepId || saved.TaskId != taskId)
            throw new InvalidDataException("The checklist response does not match the requested step.");
        return saved;
    }
}
