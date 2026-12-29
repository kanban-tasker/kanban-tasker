using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    private static ColumnDto RequireFullConfiguredColumn(ConfiguredColumnDto item, int boardId)
    {
        var full = item.Details;
        if (full is null || item.Id <= 0 || item.Id != full.Id || item.BoardId != boardId
            || full.BoardId != boardId || item.Name != full.ColumnName || item.Position != full.Position)
            throw new InvalidDataException("Complete configured column details do not match this board.");
        return full;
    }

    public async Task<ConfiguredColumnSelectionDto> GetConfiguredColumnByIdAsync(int workspaceId, int boardId,
        int columnId, CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<ConfiguredColumnSelectionDto>(
            $"api/v1/workspaces/{workspaceId}/boards/{boardId}/configured-columns/selection?columnId={columnId}",
            cancellationToken, accountAccessToken: accountAccessToken)
        ?? throw new InvalidDataException("The configured column selection response is empty.");

    public Task<PageDto<ConfiguredColumnDto>> GetConfiguredColumnsPageAsync(int workspaceId, int boardId,
        string? query, PageRequest page, CancellationToken cancellationToken = default, string? accountAccessToken = null,
        int? anchorColumnId = null, int? beforeColumnId = null) =>
        GetPageAsync<ConfiguredColumnDto>($"api/v1/workspaces/{workspaceId}/boards/{boardId}/configured-columns", page,
            new() { ["query"] = query, ["anchorColumnId"] = anchorColumnId?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["beforeColumnId"] = beforeColumnId?.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            cancellationToken, accountAccessToken);

    public async Task<ConfiguredColumnSelectionDto> GetConfiguredColumnSelectionAsync(int workspaceId, int boardId,
        string? name = null, CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<ConfiguredColumnSelectionDto>(
            $"api/v1/workspaces/{workspaceId}/boards/{boardId}/configured-columns/selection"
                + (name is null ? string.Empty : $"?name={Uri.EscapeDataString(name)}"),
            cancellationToken, accountAccessToken: accountAccessToken)
        ?? throw new InvalidDataException("The configured column selection response is empty.");
}
