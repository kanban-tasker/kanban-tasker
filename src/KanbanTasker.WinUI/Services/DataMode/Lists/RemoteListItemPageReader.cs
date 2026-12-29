using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed partial class RemoteListItemPageReader(
    KanbanApiClient api,
    IWorkspaceContext workspace,
    IBackendSessionService session,
    IApiAccessTokenProvider tokens,
    IWorkspaceDataModeService mode) :
    IClientListItemPageReader,
    IClientListCatalogReader,
    IClientListMutationService,
    IClientListItemPositionService,
    IClientListItemMutationService,
    IClientListDetailReader
{
    public bool IsCloudMode => mode.IsCloudMode;

    public async Task<System.Collections.Generic.IReadOnlyList<TaskListDto>> ReadLegacyListsAsync(int workspaceId,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        _ = await CaptureCatalogTokenAsync(workspaceId, account, cancellationToken);
        Verify(workspaceId, account, cancellationToken);

        throw new InvalidOperationException("Cloud list discovery requires the paged collection contract.");
    }

    public async Task<TaskListItemDto?> ReadItemAsync(int workspaceId, int listId, int itemId,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        Verify(workspaceId, account, cancellationToken);

        var token = await tokens.GetAccessTokenAsync(cancellationToken);
        Verify(workspaceId, account, cancellationToken);

        if (string.IsNullOrWhiteSpace(token))
        {
            throw new UnauthorizedAccessException("Sign in to load the list item.");
        }

        var item = await api.GetListItemAsync(workspaceId, listId, itemId, cancellationToken, token);
        Verify(workspaceId, account, cancellationToken);

        if (item is not null && (item.Id != itemId || item.ListId != listId))
        {
            throw new InvalidOperationException("The item belongs to another list.");
        }

        return item;
    }

    public async Task<PageDto<TaskListItemDto>> ReadAsync(int workspaceId, int listId, TaskListItemSearchOptions filters,
        PageRequest page, ClientBillingAccountContext account, CancellationToken cancellationToken,
        int? anchorItemId = null, int? beforeItemId = null)
    {
        if (anchorItemId is <= 0 || beforeItemId is <= 0 || anchorItemId.HasValue && beforeItemId.HasValue)
        {
            throw new ArgumentException("Choose one positive list-item position.");
        }

        Verify(workspaceId, account, cancellationToken);

        var token = await tokens.GetAccessTokenAsync(cancellationToken);
        Verify(workspaceId, account, cancellationToken);

        if (string.IsNullOrWhiteSpace(token))
        {
            throw new UnauthorizedAccessException("Sign in to load list items.");
        }

        var capability = await api.GetPagingCapabilitiesAsync(cancellationToken, token);
        Verify(workspaceId, account, cancellationToken);

        if (capability is not { Version: 1 } || !capability.Collections.Contains("list-items"))
        {
            throw new InvalidOperationException("This backend does not support list-item paging.");
        }

        if ((anchorItemId.HasValue || beforeItemId.HasValue) && !capability.Collections.Contains("list-item-anchors")
            || beforeItemId.HasValue && !capability.Collections.Contains("list-item-before-anchors"))
        {
            throw new InvalidOperationException("This backend does not support reversible list-item scrolling.");
        }

        var result = await api.GetListItemsPageAsync(workspaceId, listId, filters, page, cancellationToken, token,
            anchorItemId, beforeItemId);

        if (result.IsAnchoredWindow != (anchorItemId.HasValue || beforeItemId.HasValue))
        {
            throw new InvalidOperationException("The list-item window does not match the request.");
        }

        Verify(workspaceId, account, cancellationToken);

        if (result.Items.Any(item => item.Id <= 0 || item.ListId != listId))
        {
            throw new InvalidOperationException("The list-item response did not match the requested list.");
        }

        return result;
    }

    private void Verify(int workspaceId, ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsCloudMode || workspace.CurrentWorkspaceId != workspaceId || account.AccountId is not int accountId)
        {
            throw new OperationCanceledException("The list account or workspace changed.");
        }

        session.CommitAccountState(accountId, account.AuthenticationGeneration, () => { });
    }
}
