using System;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed partial class RemoteListItemPageReader
{
    public async Task<ListTaskDestination?> ReadFirstTaskDestinationAsync(int workspaceId,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        var token = await CaptureCatalogTokenAsync(workspaceId, account, cancellationToken);
        var capabilities = await api.GetPagingCapabilitiesAsync(cancellationToken, token);
        Verify(workspaceId, account, cancellationToken);

        if (capabilities is not { Version: 1 } || !capabilities.Collections.Contains("boards") ||
            !capabilities.Collections.Contains("configured-columns"))
            throw new InvalidOperationException("This backend does not support bounded copy destinations.");
        var boards = await api.GetBoardsPageAsync(workspaceId, new() { PageSize = 1 }, true, cancellationToken, token);
        Verify(workspaceId, account, cancellationToken);

        var board = boards.Items.FirstOrDefault();

        if (board is null)
        {
            return null;
        }

        var column = await api.GetConfiguredColumnSelectionAsync(workspaceId, board.Id,
            cancellationToken: cancellationToken, accountAccessToken: token);
        Verify(workspaceId, account, cancellationToken);

        return new(board.Id, column.Selected?.Name);
    }

    public async Task<TaskDto> CopyItemToTaskAsync(int workspaceId, int listId, int itemId, ListTaskDestination destination,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        var token = await CaptureCatalogTokenAsync(workspaceId, account, cancellationToken);
        var result = await api.ConvertListItemToTaskAsync(workspaceId, listId, itemId, destination.BoardId,
            destination.ColumnName, cancellationToken, token);
        Verify(workspaceId, account, cancellationToken);

        if (result is null || result.Id <= 0 || result.BoardId != destination.BoardId)
        {
            throw new InvalidOperationException("The copied task response did not match the destination.");
        }

        return result;
    }

    public async Task<TaskListItemDto> SaveItemAsync(int workspaceId, int listId, TaskListItemDto draft,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        if (draft.ListId != listId)
        {
            throw new ArgumentException("The item belongs to another list.", nameof(draft));
        }

        // Snapshot before awaiting token renewal; an editor is free to keep changing its own draft.
        var frozen = new TaskListItemDto
        {
            Id = draft.Id,
            ListId = draft.ListId,
            Title = draft.Title,
            Notes = draft.Notes,
            Tags = draft.Tags,
            IsCompleted = draft.IsCompleted,
            SortOrder = draft.SortOrder,
            DueAt = draft.DueAt,
            CompletedAt = draft.CompletedAt,
            CreatedAt = draft.CreatedAt,
            UpdatedAt = draft.UpdatedAt,
            ArchivedAt = draft.ArchivedAt,
            RecurrenceKind = draft.RecurrenceKind,
            RecurrenceInterval = draft.RecurrenceInterval,
            RecurrenceSourceItemId = draft.RecurrenceSourceItemId
        };

        var token = await CaptureCatalogTokenAsync(workspaceId, account, cancellationToken);
        var result = await api.SaveListItemAsync(workspaceId, listId, frozen, cancellationToken, token);
        Verify(workspaceId, account, cancellationToken);
        ValidateSavedItem(result, listId, frozen.Id);

        return result;
    }

    public async Task<TaskListItemDto> ToggleItemAsync(int workspaceId, int listId, int itemId, bool completed,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        var token = await CaptureCatalogTokenAsync(workspaceId, account, cancellationToken);
        var result = await api.ToggleListItemAsync(workspaceId, listId, itemId, completed, cancellationToken, token);
        Verify(workspaceId, account, cancellationToken);
        ValidateSavedItem(result, listId, itemId);

        return result;
    }

    public async Task ArchiveItemAsync(int workspaceId, int listId, int itemId,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        var token = await CaptureCatalogTokenAsync(workspaceId, account, cancellationToken);
        await api.DeleteListItemAsync(workspaceId, listId, itemId, cancellationToken, token);
        Verify(workspaceId, account, cancellationToken);
    }

    public async Task ArchiveListAsync(int workspaceId, int listId,
        ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        var token = await CaptureCatalogTokenAsync(workspaceId, account, cancellationToken);
        await api.DeleteListAsync(workspaceId, listId, cancellationToken, token);
        Verify(workspaceId, account, cancellationToken);
    }

    private static void ValidateSavedItem(TaskListItemDto? item, int listId, int requestedId)
    {
        if (item is null || item.Id <= 0 || item.ListId != listId || (requestedId > 0 && item.Id != requestedId))
        {
            throw new InvalidOperationException("The mutation response did not match the requested list item.");
        }

    }
}
