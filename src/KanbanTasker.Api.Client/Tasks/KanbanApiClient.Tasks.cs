using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<IReadOnlyList<TaskDto>> GetTasksAsync(int workspaceId, TaskSearchOptions options, CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        if (options.AnchorTaskId.HasValue || options.BeforeTaskId.HasValue)
            throw new ArgumentException("Complete task catalogs cannot begin at a partial task window.", nameof(options));
        var catalog = await ReadCompleteCollectionAsync(page => GetTasksPageAsync(workspaceId, options, page,
            cancellationToken: cancellationToken, accountAccessToken: accountAccessToken, includeMetadata: true), cancellationToken);
        if (catalog.Select(item => item.Id).Distinct().Count() != catalog.Count)
            throw new InvalidDataException("Task metadata contains duplicate identities.");
        return catalog.Select(item => RequireFullTaskMetadata(item, options.BoardId)).ToArray();
    }

    public async Task<TaskDto?> GetTaskAsync(int taskId, CancellationToken cancellationToken = default) =>
        await GetJsonAsync<TaskDto>($"api/v1/tasks/{taskId}", cancellationToken);

    public async Task<TaskDto?> GetTaskAsync(int workspaceId, int taskId, CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<TaskDto>($"api/v1/workspaces/{workspaceId}/tasks/{taskId}", cancellationToken, accountAccessToken: accountAccessToken);

    public async Task<TaskDto> SaveTaskAsync(TaskDto task, CancellationToken cancellationToken = default)
    {
        var response = task.Id == 0
            ? await httpClient.PostAsJsonAsync("api/v1/tasks", task, cancellationToken)
            : await httpClient.PatchAsJsonAsync($"api/v1/tasks/{task.Id}", task, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskDto>(cancellationToken))!;
    }

    public async Task<TaskDto> SaveTaskAsync(int workspaceId, TaskDto task, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(task.Id == 0 ? HttpMethod.Post : HttpMethod.Patch,
            task.Id == 0 ? $"api/v1/workspaces/{workspaceId}/tasks" : $"api/v1/workspaces/{workspaceId}/tasks/{task.Id}",
            JsonContent.Create(task), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskDto>(cancellationToken))!;
    }

    public async Task<MoveTaskResultDto> MoveTaskAsync(int taskId, MoveTaskRequestDto request, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync($"api/v1/tasks/{taskId}/move", request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<MoveTaskResultDto>(cancellationToken))!;
    }

    public async Task<MoveTaskResultDto> MoveTaskAsync(int workspaceId, int taskId, MoveTaskRequestDto request, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post, $"api/v1/workspaces/{workspaceId}/tasks/{taskId}/move",
            JsonContent.Create(request), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<MoveTaskResultDto>(cancellationToken))!;
    }

    public async Task ArchiveTaskAsync(int taskId, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsync($"api/v1/tasks/{taskId}/archive", null, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task ArchiveTaskAsync(int workspaceId, int taskId, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post, $"api/v1/workspaces/{workspaceId}/tasks/{taskId}/archive",
            null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeleteTaskAsync(int taskId, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.DeleteAsync($"api/v1/tasks/{taskId}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeleteTaskAsync(int workspaceId, int taskId, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Delete, $"api/v1/workspaces/{workspaceId}/tasks/{taskId}",
            null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<TaskStepDto>> GetStepsAsync(int workspaceId, int taskId, CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await ReadCompleteCollectionAsync(page => GetTaskStepsPageAsync(workspaceId, taskId, page,
            cancellationToken, accountAccessToken), cancellationToken);

    public async Task<TaskStepDto> SaveStepAsync(TaskStepDto step, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync($"api/v1/tasks/{step.TaskId}/steps", step, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskStepDto>(cancellationToken))!;
    }

    public async Task<TaskStepDto> SaveStepAsync(int workspaceId, TaskStepDto step, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post, $"api/v1/workspaces/{workspaceId}/tasks/{step.TaskId}/steps",
            JsonContent.Create(step), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskStepDto>(cancellationToken))!;
    }

    [Obsolete("Use the workspace-scoped checklist reorder route.")]
    public async Task ReorderStepsAsync(
        int taskId,
        IReadOnlyList<int> orderedStepIds,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync(
            $"api/v1/tasks/{taskId}/steps/reorder",
            orderedStepIds,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task ReorderStepsAsync(
        int workspaceId,
        int taskId,
        IReadOnlyList<int> orderedStepIds,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync(
            $"api/v1/workspaces/{workspaceId}/tasks/{taskId}/steps/reorder",
            new ReorderTaskStepsRequestDto(orderedStepIds),
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeleteStepAsync(int taskId, int stepId, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.DeleteAsync($"api/v1/tasks/{taskId}/steps/{stepId}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeleteStepAsync(int workspaceId, int taskId, int stepId, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Delete, $"api/v1/workspaces/{workspaceId}/tasks/{taskId}/steps/{stepId}",
            null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<TaskActivityEntryDto>> GetActivityAsync(int workspaceId, int taskId, CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await ReadCompleteCollectionAsync(page => GetTaskActivityPageAsync(workspaceId, taskId, page,
            cancellationToken, accountAccessToken), cancellationToken);

    public async Task<TaskActivityEntryDto> AddActivityAsync(int taskId, CreateTaskActivityEntryRequestDto request, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync($"api/v1/tasks/{taskId}/activity", request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskActivityEntryDto>(cancellationToken))!;
    }

    public async Task<TaskActivityEntryDto> AddActivityAsync(int workspaceId, int taskId, CreateTaskActivityEntryRequestDto request, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post,
            $"api/v1/workspaces/{workspaceId}/tasks/{taskId}/activity", JsonContent.Create(request), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskActivityEntryDto>(cancellationToken))!;
    }

    public async Task<TaskActivityEntryDto> UpdateActivityAsync(int taskId, int activityId, UpdateTaskActivityEntryRequestDto request, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PatchAsJsonAsync($"api/v1/tasks/{taskId}/activity/{activityId}", request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskActivityEntryDto>(cancellationToken))!;
    }

    public async Task<TaskActivityEntryDto> UpdateActivityAsync(int workspaceId, int taskId, int activityId, UpdateTaskActivityEntryRequestDto request, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Patch,
            $"api/v1/workspaces/{workspaceId}/tasks/{taskId}/activity/{activityId}", JsonContent.Create(request), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskActivityEntryDto>(cancellationToken))!;
    }

    public async Task DeleteActivityAsync(int taskId, int activityId, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.DeleteAsync($"api/v1/tasks/{taskId}/activity/{activityId}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeleteActivityAsync(int workspaceId, int taskId, int activityId, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Delete,
            $"api/v1/workspaces/{workspaceId}/tasks/{taskId}/activity/{activityId}", null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }
}
