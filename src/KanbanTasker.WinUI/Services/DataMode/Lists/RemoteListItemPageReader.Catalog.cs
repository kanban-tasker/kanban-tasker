using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed partial class RemoteListItemPageReader
{
    public async Task<TaskListDto> SaveListAsync(int workspaceId, TaskListDto list,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        var draft = new TaskListDto
        {
            Id = list.Id,
            WorkspaceId = workspaceId,
            Name = list.Name,
            Notes = list.Notes,
            ColorHex = list.ColorHex,
            IconKey = list.IconKey,
            SortOrder = list.SortOrder,
            ArchivedAt = list.ArchivedAt
        };

        var token = await CaptureCatalogTokenAsync(workspaceId, account, cancellationToken);

        if (draft.Id == 0)
        {
            var capabilities = await api.GetPagingCapabilitiesAsync(cancellationToken, token);
            Verify(workspaceId, account, cancellationToken);

            if (capabilities is not { Version: 1 } || !capabilities.Collections.Contains("list-append"))
            {
                throw new InvalidOperationException("This backend does not support safe list append ordering.");
            }

            draft.AppendToEnd = true;
            draft.SortOrder = 0;
        }

        Verify(workspaceId, account, cancellationToken);

        var saved = await api.SaveListAsync(workspaceId, draft, cancellationToken, token);
        Verify(workspaceId, account, cancellationToken);

        if (saved.WorkspaceId != workspaceId || saved.Id <= 0 || (draft.Id > 0 && saved.Id != draft.Id))
        {
            throw new InvalidOperationException("The saved list response did not match the requested workspace or list.");
        }

        return saved;
    }

    public async Task<bool> SupportsCatalogAsync(int workspaceId, ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        var token = await CaptureCatalogTokenAsync(workspaceId, account, cancellationToken);
        var capabilities = await api.GetPagingCapabilitiesAsync(cancellationToken, token);
        Verify(workspaceId, account, cancellationToken);

        if (capabilities is not { Version: 1 } || !capabilities.Collections.Contains("lists"))
        {
            throw new InvalidOperationException("This backend does not support list discovery paging.");
        }

        return true;
    }

    public async Task<PageDto<TaskListSummaryDto>> ReadCatalogAsync(int workspaceId, DiscoveryPageFilters filters,
        PageRequest page, ClientBillingAccountContext account, CancellationToken cancellationToken,
        int? anchorListId = null, int? beforeListId = null)
    {
        if (anchorListId is <= 0 || beforeListId is <= 0 || anchorListId.HasValue && beforeListId.HasValue)
        {
            throw new ArgumentException("Choose one positive list position.");
        }

        var token = await CaptureCatalogTokenAsync(workspaceId, account, cancellationToken);

        if (anchorListId is not null || beforeListId is not null)
        {
            var capabilities = await api.GetPagingCapabilitiesAsync(cancellationToken, token);
            Verify(workspaceId, account, cancellationToken);

            if (capabilities?.Version != 1 || !capabilities.Collections.Contains("list-anchors")
                || beforeListId.HasValue && !capabilities.Collections.Contains("list-before-anchors"))
            {
                throw new InvalidOperationException("This backend does not support reversible list scrolling.");
            }

        }
        var result = await api.GetListsPageAsync(workspaceId, page, false, cancellationToken, token, filters,
            anchorListId, beforeListId: beforeListId);
        Verify(workspaceId, account, cancellationToken);

        if (result.Items.Any(list => list.Id <= 0 || list.WorkspaceId != workspaceId))
        {
            throw new InvalidOperationException("The list response did not match the requested workspace.");
        }

        if (result.IsAnchoredWindow != (anchorListId is not null || beforeListId is not null))
        {
            throw new InvalidOperationException("The list window did not match the request.");
        }

        return result;
    }

    public async Task<TaskListMetadataDto> ReadMetadataAsync(int workspaceId, int listId,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        var token = await CaptureCatalogTokenAsync(workspaceId, account, cancellationToken);
        var result = await api.GetListMetadataAsync(workspaceId, listId, cancellationToken, token);
        Verify(workspaceId, account, cancellationToken);

        if (result.Id != listId || result.WorkspaceId != workspaceId)
        {
            throw new InvalidOperationException("The list response did not match the requested workspace.");
        }

        return result;
    }

    private async Task<string> CaptureCatalogTokenAsync(int workspaceId, ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        Verify(workspaceId, account, cancellationToken);

        var token = await tokens.GetAccessTokenAsync(cancellationToken);
        Verify(workspaceId, account, cancellationToken);

        return string.IsNullOrWhiteSpace(token) ? throw new UnauthorizedAccessException("Sign in to load lists.") : token;
    }
}
