using System;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.Workspaces;

public sealed partial class RemoteWorkspaceSelectionDataSource
{
    public async Task<WorkspaceDto?> FindWorkspaceAsync(
        int workspaceId, CancellationToken cancellationToken = default,
        ClientBillingAccountContext? account = null)
    {
        var token = await GetDiscoveryTokenAsync(account, cancellationToken);
        try
        {
            return await apiClient.GetWorkspaceAsync(workspaceId, cancellationToken, token);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        finally
        {
            VerifyDiscoveryOwner(account, cancellationToken);
        }
    }

    public async Task<PageDto<WorkspaceDto>> ReadPageAsync(
        PageRequest page, DiscoveryPageFilters filters, CancellationToken cancellationToken = default,
        ClientBillingAccountContext? account = null, int? anchorWorkspaceId = null, int? beforeWorkspaceId = null)
    {
        var token = await GetDiscoveryTokenAsync(account, cancellationToken);
        var capabilities = await apiClient.GetPagingCapabilitiesAsync(cancellationToken, token);
        VerifyDiscoveryOwner(account, cancellationToken);
        if (capabilities is not { Version: 1 } || !capabilities.Collections.Contains("workspaces"))
            throw new InvalidOperationException("This backend does not support the required workspace paging contract.");
        if (anchorWorkspaceId is not null && !capabilities.Collections.Contains("workspace-anchors"))
            throw new InvalidOperationException("This backend does not support the required workspace scroll preservation contract.");
        if (!capabilities.Collections.Contains("workspace-before-anchors"))
            throw new InvalidOperationException("This backend does not support the required reversible workspace catalog.");
        var result = await apiClient.GetWorkspacesPageAsync(page, cancellationToken: cancellationToken,
            accountAccessToken: token, filters: filters, anchorWorkspaceId: anchorWorkspaceId, beforeWorkspaceId: beforeWorkspaceId);
        VerifyDiscoveryOwner(account, cancellationToken);
        if (result.IsAnchoredWindow != (anchorWorkspaceId is not null || beforeWorkspaceId is not null))
            throw new InvalidOperationException("The workspace window did not match the request.");
        return result;
    }
}
