using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed partial class RemoteBoardReadService
{
    public async Task<System.Collections.Generic.IReadOnlyList<TaskListDto>> ReadLegacyCopyListsAsync(int workspaceId,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var capabilities = await ReadPageCapabilitiesAsync(workspaceId, account, token, cancellationToken);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (capabilities is not null)
        {
            throw new InvalidOperationException("Use the paged copy destination selector for this backend.");
        }

        var result = await apiClient.GetListsAsync(workspaceId, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (result.Any(row => row.WorkspaceId != workspaceId || row.Id <= 0))
        {
            throw new InvalidOperationException("The copy destinations do not match the requested workspace.");
        }

        return result;
    }

    public async Task<PageDto<TaskListSummaryDto>> ReadCopyListsAsync(int workspaceId, string query, PageRequest page,
        ClientBillingAccountContext account, CancellationToken cancellationToken, int? anchorListId = null, int? beforeListId = null)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        await RequireDestinationCapabilityAsync(workspaceId, "lists", account, token, cancellationToken);

        if (anchorListId.HasValue) await RequireDestinationCapabilityAsync(workspaceId, "list-anchors", account, token, cancellationToken);
        if (beforeListId.HasValue) await RequireDestinationCapabilityAsync(workspaceId, "list-before-anchors", account, token, cancellationToken);
        var result = await apiClient.GetListsPageAsync(workspaceId, page, false, cancellationToken, token,
            new() { Query = query, Archive = "active" }, anchorListId: anchorListId, beforeListId: beforeListId);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (result.IsAnchoredWindow != (anchorListId.HasValue || beforeListId.HasValue))
        {
            throw new InvalidOperationException("The copy destination window did not match the request.");
        }

        if (result.Items.Any(row => row.WorkspaceId != workspaceId || row.Id <= 0))
        {
            throw new InvalidOperationException("The copy destinations do not match the requested workspace.");
        }

        return result;
    }

    public async Task<PageDto<ConfiguredColumnDto>> ReadMoveColumnsAsync(int workspaceId, int boardId, string query, PageRequest page,
        ClientBillingAccountContext account, CancellationToken cancellationToken, int? anchorColumnId = null, int? beforeColumnId = null)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        await RequireDestinationCapabilityAsync(workspaceId, "configured-columns", account, token, cancellationToken);

        if (anchorColumnId.HasValue) await RequireDestinationCapabilityAsync(workspaceId, "configured-column-anchors", account, token, cancellationToken);
        if (beforeColumnId.HasValue) await RequireDestinationCapabilityAsync(workspaceId, "configured-column-anchors", account, token, cancellationToken);
        var result = await apiClient.GetConfiguredColumnsPageAsync(workspaceId, boardId, query, page, cancellationToken, token,
            anchorColumnId, beforeColumnId);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (result.IsAnchoredWindow != (anchorColumnId.HasValue || beforeColumnId.HasValue))
        {
            throw new InvalidOperationException("The move destination window did not match the request.");
        }

        if (result.Items.Any(row => row.BoardId != boardId || row.Id <= 0))
        {
            throw new InvalidOperationException("The move destinations do not match the requested board.");
        }

        return result;
    }

    public async Task<ConfiguredColumnSelectionDto> ReadEditorColumnSelectionAsync(int workspaceId, int boardId, string? name,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        await RequireDestinationCapabilityAsync(workspaceId, "configured-column-anchors", account, token, cancellationToken);
        var result = await apiClient.GetConfiguredColumnSelectionAsync(workspaceId, boardId, name, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        return result;
    }

    public async Task<ConfiguredColumnSelectionDto> ReadEditorColumnByIdAsync(int workspaceId, int boardId, int columnId,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        await RequireDestinationCapabilityAsync(workspaceId, "configured-column-anchors", account, token, cancellationToken);
        var result = await apiClient.GetConfiguredColumnByIdAsync(workspaceId, boardId, columnId, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        return result;
    }

    public async Task<TaskListItemDto> CopyTaskToListAsync(int workspaceId, int taskId, int listId,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var result = await apiClient.ConvertTaskToListItemAsync(workspaceId, listId, taskId, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (result is null || result.Id <= 0 || result.ListId != listId)
        {
            throw new InvalidOperationException("The copied item response did not match the destination list.");
        }

        return result;
    }

    private async Task RequireDestinationCapabilityAsync(int workspaceId, string collection,
        ClientBillingAccountContext account, string token, CancellationToken cancellationToken)
    {
        var capabilities = await ReadPageCapabilitiesAsync(workspaceId, account, token, cancellationToken);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (capabilities?.Version != 1 || !capabilities.Collections.Contains(collection))
        {
            throw new InvalidOperationException("This backend does not support paged destinations. Refresh the board after upgrading the server.");
        }

    }
}
