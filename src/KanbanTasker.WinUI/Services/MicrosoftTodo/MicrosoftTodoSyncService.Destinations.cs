using System;
using System.Collections.Generic;
using System.Net;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.MicrosoftTodo;

public sealed partial class MicrosoftTodoSyncService
{
    private Task<IReadOnlyList<T>> RejectCloudDestinationSnapshotAsync<T>(MicrosoftTodoImportContext owner) =>
        RunOwnedCloudOperationAsync(owner, _ => Task.FromException<IReadOnlyList<T>>(
            new NotSupportedException("Cloud import destinations must use bounded collection reads.")));

    public Task<bool> SupportsDestinationPagingAsync(MicrosoftTodoImportContext owner) => !owner.IsCloudMode
        ? Task.FromResult(false)
        : RunOwnedCloudOperationAsync(owner, async token =>
        {
            var capabilities = await apiClient.GetPagingCapabilitiesAsync(accountAccessToken: token);
            if (capabilities is null || capabilities.Version != 1 || !capabilities.Collections.Contains("workspaces") ||
                !capabilities.Collections.Contains("workspace-anchors") || !capabilities.Collections.Contains("workspace-before-anchors") ||
                !capabilities.Collections.Contains("boards") || !capabilities.Collections.Contains("board-anchors") ||
                !capabilities.Collections.Contains("board-before-anchors") || !capabilities.Collections.Contains("configured-columns")
                || !capabilities.Collections.Contains("configured-column-anchors"))
                throw new InvalidOperationException("This backend does not support paged import destinations.");
            return true;
        });

    public Task<PageDto<WorkspaceDto>> ReadWorkspacesAsync(string query, PageRequest page, MicrosoftTodoImportContext owner,
        CancellationToken cancellationToken, int? anchorWorkspaceId = null, int? beforeWorkspaceId = null) => RunOwnedCloudOperationAsync(owner, token =>
        apiClient.GetWorkspacesPageAsync(page, cancellationToken: cancellationToken, accountAccessToken: token,
            filters: new() { Query = query, Archive = "active" }, anchorWorkspaceId: anchorWorkspaceId, beforeWorkspaceId: beforeWorkspaceId));

    public async Task<WorkspaceDto?> ReadWorkspaceAsync(int workspaceId, MicrosoftTodoImportContext owner)
    {
        try { return await RunOwnedCloudOperationAsync(owner, token => apiClient.GetWorkspaceAsync(workspaceId, accountAccessToken: token)); }
        catch (KanbanApiException exception) when (exception.StatusCode == HttpStatusCode.NotFound) { return null; }
    }

    public Task<PageDto<BoardSummaryDto>> ReadBoardsAsync(int workspaceId, string query, PageRequest page,
        MicrosoftTodoImportContext owner, CancellationToken cancellationToken, int? anchorBoardId = null, int? beforeBoardId = null) => RunOwnedCloudOperationAsync(owner, token =>
        apiClient.GetBoardsPageAsync(workspaceId, page, cancellationToken: cancellationToken, accountAccessToken: token,
            filters: new() { Query = query, Archive = "active" }, anchorBoardId: anchorBoardId, beforeBoardId: beforeBoardId));

    public async Task<BoardMetadataDto?> ReadBoardAsync(int workspaceId, int boardId, MicrosoftTodoImportContext owner)
    {
        try { return await RunOwnedCloudOperationAsync(owner, token => apiClient.GetBoardMetadataAsync(workspaceId, boardId, accountAccessToken: token)); }
        catch (KanbanApiException exception) when (exception.StatusCode == HttpStatusCode.NotFound) { return null; }
    }

    public Task<PageDto<ConfiguredColumnDto>> ReadColumnsAsync(int workspaceId, int boardId, string query, PageRequest page,
        MicrosoftTodoImportContext owner, CancellationToken cancellationToken, int? anchorColumnId = null, int? beforeColumnId = null) => RunOwnedCloudOperationAsync(owner, token =>
        apiClient.GetConfiguredColumnsPageAsync(workspaceId, boardId, query, page, cancellationToken, token, anchorColumnId, beforeColumnId));

    public Task<ConfiguredColumnSelectionDto> ReadColumnAsync(int workspaceId, int boardId, int columnId,
        MicrosoftTodoImportContext owner, CancellationToken cancellationToken) => RunOwnedCloudOperationAsync(owner, token =>
        apiClient.GetConfiguredColumnByIdAsync(workspaceId, boardId, columnId, cancellationToken, token));

    public Task<ConfiguredColumnSelectionDto> ReadColumnSelectionAsync(int workspaceId, int boardId, string? name,
        MicrosoftTodoImportContext owner, CancellationToken cancellationToken) => RunOwnedCloudOperationAsync(owner, token =>
        apiClient.GetConfiguredColumnSelectionAsync(workspaceId, boardId, name, cancellationToken, token));
}
