using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed partial class RemoteListItemPageReader
{
    public async Task MoveOneStepAsync(int workspaceId, int listId, int itemId, int direction, string collectionVersion,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        if (direction is not (-1 or 1))
        {
            throw new ArgumentOutOfRangeException(nameof(direction));
        }

        var token = await CaptureCatalogTokenAsync(workspaceId, account, cancellationToken);
        var capabilities = await api.GetPagingCapabilitiesAsync(cancellationToken, token);
        Verify(workspaceId, account, cancellationToken);

        if (capabilities is null)
        {
            await MoveLegacyStepAsync(workspaceId, listId, itemId, direction, token, account, cancellationToken);
            return;
        }
        if (capabilities.Version != 1 || !capabilities.Collections.Contains("list-item-step"))
        {
            throw new InvalidOperationException("This backend does not support safe list-item step ordering.");
        }

        var result = await api.MoveListItemAsync(workspaceId, listId, itemId,
            new MoveListItemRequestDto { Direction = direction, CollectionVersion = collectionVersion }, cancellationToken, token);
        Verify(workspaceId, account, cancellationToken);

        if (result.Id != itemId || result.ListId != listId)
        {
            throw new InvalidOperationException("The list move response did not match the requested item.");
        }

    }

    private async Task MoveLegacyStepAsync(int workspaceId, int listId, int itemId, int direction, string token,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        var rows = await api.GetListItemsAsync(workspaceId, listId, new() { IncludeCompleted = true }, cancellationToken, token);
        Verify(workspaceId, account, cancellationToken);

        var ordered = rows.Where(row => row.ArchivedAt is null).OrderBy(row => row.SortOrder).ThenBy(row => row.Id).ToList();
        var index = ordered.FindIndex(row => row.Id == itemId);
        var target = index + direction;

        if (index < 0 || target < 0 || target >= ordered.Count)
        {
            return;
        }

        (ordered[index], ordered[target]) = (ordered[target], ordered[index]);
        await api.ReorderListItemsAsync(workspaceId, listId, ordered.Select(row => row.Id).ToArray(), cancellationToken, token);
        Verify(workspaceId, account, cancellationToken);
    }
}
