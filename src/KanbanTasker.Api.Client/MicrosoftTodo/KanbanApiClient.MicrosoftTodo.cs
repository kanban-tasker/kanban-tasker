using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<ProviderAuthorizeUrlDto> StartMicrosoftTodoConnectAsync(
        string returnUrl,
        string clientKind,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync("api/v1/microsoft-todo/connect", new ProviderConnectRequestDto
        {
            ReturnUrl = returnUrl,
            ClientKind = clientKind
        }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ProviderAuthorizeUrlDto>(cancellationToken))!;
    }

    public async Task<MicrosoftTodoStatusDto> GetMicrosoftTodoStatusAsync(CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<MicrosoftTodoStatusDto>("api/v1/microsoft-todo/status", cancellationToken, suppressUnavailableException: true, accountAccessToken: accountAccessToken)
        ?? new MicrosoftTodoStatusDto();

    public async Task<MicrosoftTodoStatusDto> DisconnectMicrosoftTodoAsync(CancellationToken cancellationToken = default)
    {
        var response = await httpClient.DeleteAsync("api/v1/microsoft-todo/connection", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<MicrosoftTodoStatusDto>(cancellationToken))!;
    }

    public async Task<MicrosoftTodoSnapshotDto> RefreshMicrosoftTodoAsync(CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsync("api/v1/microsoft-todo/refresh", null, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<MicrosoftTodoSnapshotDto>(cancellationToken))!;
    }

    public async Task<IReadOnlyList<MicrosoftTodoListCacheDto>> GetMicrosoftTodoListsAsync(CancellationToken cancellationToken = default) =>
        await GetJsonAsync<IReadOnlyList<MicrosoftTodoListCacheDto>>("api/v1/microsoft-todo/lists", cancellationToken) ?? [];

    public async Task<IReadOnlyList<MicrosoftTodoTaskCacheDto>> GetMicrosoftTodoTasksAsync(CancellationToken cancellationToken = default) =>
        await GetJsonAsync<IReadOnlyList<MicrosoftTodoTaskCacheDto>>("api/v1/microsoft-todo/tasks", cancellationToken) ?? [];

    public async Task<MicrosoftTodoTaskCacheDto> SetMicrosoftTodoCompletionAsync(
        string listId,
        string taskId,
        bool isCompleted,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Patch,
            $"api/v1/microsoft-todo/tasks/{Uri.EscapeDataString(listId)}/{Uri.EscapeDataString(taskId)}/completion",
            JsonContent.Create(new MicrosoftTodoCompletionRequestDto { IsCompleted = isCompleted }), accountAccessToken,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<MicrosoftTodoTaskCacheDto>(cancellationToken))!;
    }

    public async Task<TaskDto> ImportMicrosoftTodoTaskAsync(
        string listId,
        string taskId,
        MicrosoftTodoAddOptions options,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post,
            $"api/v1/microsoft-todo/tasks/{Uri.EscapeDataString(listId)}/{Uri.EscapeDataString(taskId)}/import",
            JsonContent.Create(options), accountAccessToken,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskDto>(cancellationToken))!;
    }

    public async Task<MicrosoftTodoBulkResultDto> ImportMicrosoftTodoTasksAsync(
        MicrosoftTodoBulkImportRequestDto request,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post, "api/v1/microsoft-todo/import", JsonContent.Create(request), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<MicrosoftTodoBulkResultDto>(cancellationToken))!;
    }
}
