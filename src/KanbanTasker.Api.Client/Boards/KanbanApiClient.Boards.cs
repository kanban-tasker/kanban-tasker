using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<IReadOnlyList<BoardDto>> GetBoardsAsync(int workspaceId, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        var catalog = await ReadCompleteCollectionAsync(page => GetBoardsPageAsync(workspaceId, page,
            includeArchived: true, cancellationToken: cancellationToken, accountAccessToken: accountAccessToken,
            includeMetadata: true), cancellationToken);
        if (catalog.Select(item => item.Id).Distinct().Count() != catalog.Count)
            throw new InvalidDataException("Board metadata contains duplicate identities.");
        return catalog.Select(item => RequireFullBoardMetadata(item, workspaceId)).ToArray();
    }

    private static BoardDto RequireFullBoardMetadata(BoardSummaryDto item, int workspaceId)
    {
        var full = item.Metadata;
        if (full is null || full.Notes is null || item.Id <= 0 || item.Id != full.Id || item.WorkspaceId != workspaceId
            || full.WorkspaceId != workspaceId || item.Name != full.Name || item.CreatedAt != full.CreatedAt
            || item.ArchivedAt != full.ArchivedAt)
            throw new InvalidDataException("Complete board metadata does not match its collection item.");
        return new()
        {
            Id = full.Id,
            WorkspaceId = full.WorkspaceId,
            Name = full.Name,
            Notes = full.Notes,
            CreatedAt = full.CreatedAt,
            ArchivedAt = full.ArchivedAt
        };
    }

    public async Task<BoardDto?> GetBoardAsync(int boardId, CancellationToken cancellationToken = default) =>
        await GetJsonAsync<BoardDto>($"api/v1/boards/{boardId}", cancellationToken);

    public async Task<BoardDto?> GetBoardAsync(int workspaceId, int boardId, CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<BoardDto>($"api/v1/workspaces/{workspaceId}/boards/{boardId}", cancellationToken, accountAccessToken: accountAccessToken);

    public async Task<BoardDto> SaveBoardAsync(BoardDto board, CancellationToken cancellationToken = default)
    {
        var response = board.Id == 0
            ? await httpClient.PostAsJsonAsync("api/v1/boards", board, cancellationToken)
            : await httpClient.PatchAsJsonAsync($"api/v1/boards/{board.Id}", board, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<BoardDto>(cancellationToken))!;
    }

    public async Task<BoardDto> SaveBoardAsync(int workspaceId, BoardDto board, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(board.Id == 0 ? HttpMethod.Post : HttpMethod.Patch,
            board.Id == 0 ? $"api/v1/workspaces/{workspaceId}/boards" : $"api/v1/workspaces/{workspaceId}/boards/{board.Id}",
            JsonContent.Create(board), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<BoardDto>(cancellationToken))!;
    }

    public async Task DeleteBoardAsync(int boardId, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.DeleteAsync($"api/v1/boards/{boardId}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeleteBoardAsync(int workspaceId, int boardId, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Delete,
            $"api/v1/workspaces/{workspaceId}/boards/{boardId}", null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<ColumnDto>> GetColumnsAsync(int workspaceId, int boardId,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        var configured = await ReadCompleteCollectionAsync(page => GetConfiguredColumnsPageAsync(
            workspaceId, boardId, null, page, cancellationToken, accountAccessToken), cancellationToken);
        return configured.Select(item => RequireFullConfiguredColumn(item, boardId)).ToArray();
    }

    public async Task<ColumnDto> SaveColumnAsync(ColumnDto column, CancellationToken cancellationToken = default)
    {
        var response = column.Id == 0
            ? await httpClient.PostAsJsonAsync($"api/v1/boards/{column.BoardId}/columns", column, cancellationToken)
            : await httpClient.PatchAsJsonAsync($"api/v1/columns/{column.Id}", column, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ColumnDto>(cancellationToken))!;
    }

    public async Task<ColumnDto> SaveColumnAsync(int workspaceId, ColumnDto column, CancellationToken cancellationToken = default)
    {
        var response = column.Id == 0
            ? await httpClient.PostAsJsonAsync($"api/v1/workspaces/{workspaceId}/boards/{column.BoardId}/columns", column, cancellationToken)
            : await httpClient.PatchAsJsonAsync($"api/v1/workspaces/{workspaceId}/boards/{column.BoardId}/columns/{column.Id}", column, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ColumnDto>(cancellationToken))!;
    }

    public async Task DeleteColumnAsync(int boardId, int columnId, bool deleteTasks, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.DeleteAsync($"api/v1/boards/{boardId}/columns/{columnId}?deleteTasks={deleteTasks}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeleteColumnAsync(int workspaceId, int boardId, int columnId, bool deleteTasks, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.DeleteAsync($"api/v1/workspaces/{workspaceId}/boards/{boardId}/columns/{columnId}?deleteTasks={deleteTasks}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task ReorderColumnsAsync(int boardId, IReadOnlyList<int> orderedColumnIds, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync($"api/v1/boards/{boardId}/columns/reorder", orderedColumnIds, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task ReorderColumnsAsync(int workspaceId, int boardId, IReadOnlyList<int> orderedColumnIds, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync($"api/v1/workspaces/{workspaceId}/boards/{boardId}/columns/reorder", orderedColumnIds, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    /// <summary>Explicit complete scalar catalog. Task children retain their own collection contracts.</summary>
}
