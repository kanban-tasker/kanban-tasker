using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<TaskDto> ConvertListItemToTaskAsync(int workspaceId, int listId, int itemId,
        ConvertListItemToTaskRequest request, string accountAccessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountAccessToken);
        var validDestination = request.UseDefaultColumnWhenEmpty
            ? request.ExpectedColumnId is null && request.ColumnName is null
            : request.ExpectedColumnId is > 0;
        if (request.BoardId <= 0 || !validDestination || request.OperationId is null || request.OperationId == Guid.Empty)
            throw new ArgumentException("Recoverable conversion requires an exact column or explicit empty-board default and a stable operation identity.", nameof(request));
        using var response = await SendAccountRequestAsync(HttpMethod.Post,
            $"api/v1/workspaces/{workspaceId}/lists/{listId}/items/{itemId}/convert-to-task",
            JsonContent.Create(request), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<TaskDto>(cancellationToken)
            ?? throw new InvalidOperationException("The conversion response was empty; recover its operation status before another write.");
    }

    public async Task<ListItemConversionStatusDto> GetListItemConversionStatusAsync(int workspaceId, int listId,
        int itemId, Guid operationId, string accountAccessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountAccessToken);
        if (operationId == Guid.Empty) throw new ArgumentException("An operation identity is required.", nameof(operationId));
        using var response = await SendAccountRequestAsync(HttpMethod.Get,
            $"api/v1/workspaces/{workspaceId}/lists/{listId}/items/{itemId}/conversion-operations/{operationId:D}",
            null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<ListItemConversionStatusDto>(cancellationToken)
            ?? throw new InvalidOperationException("The conversion status response was empty.");
    }
}
