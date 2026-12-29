using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public partial class KanbanApiClient
{
    public Task<ColumnMutationResultDto> WriteColumnAsync(int workspaceId, int boardId, ColumnWriteRequestDto request,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) => SendColumnMutationAsync(
            $"api/v1/workspaces/{workspaceId}/boards/{boardId}/columns/write", request, cancellationToken, accountAccessToken);

    public Task<ColumnMutationResultDto> MoveColumnAsync(int workspaceId, int boardId, int columnId, ColumnPositionRequestDto request,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) => SendColumnMutationAsync(
            $"api/v1/workspaces/{workspaceId}/boards/{boardId}/columns/{columnId}/position", request, cancellationToken, accountAccessToken);

    public Task<ColumnMutationResultDto> RemoveColumnAsync(int workspaceId, int boardId, int columnId, ColumnDeleteRequestDto request,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) => SendColumnMutationAsync(
            $"api/v1/workspaces/{workspaceId}/boards/{boardId}/columns/{columnId}/remove", request, cancellationToken, accountAccessToken);

    public Task<ColumnMutationResultDto> ReorderColumnsIncrementalAsync(int workspaceId, int boardId, ColumnOrderRequestDto request,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) => SendColumnMutationAsync(
            $"api/v1/workspaces/{workspaceId}/boards/{boardId}/columns/positions", request, cancellationToken, accountAccessToken);

    private async Task<ColumnMutationResultDto> SendColumnMutationAsync<T>(string path, T request,
        CancellationToken cancellationToken, string? accountAccessToken)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post, path, JsonContent.Create(request),
            accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<ColumnMutationResultDto>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The column mutation response was empty.");
    }
}
