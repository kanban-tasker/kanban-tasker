using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class ListsViewModel
{
    private async Task MoveOwnedItemAsync(TaskListItemDto item, int direction)
    {
        var owner = CaptureItemQuery();
        var generation = _listSelectionGeneration;
        if (owner is null || item.ListId != owner.ListId || direction is not (-1 or 1)) return;
        bool Current() => generation == _listSelectionGeneration && CaptureItemQuery() == owner;
        var outcome = await MutateOwnedItemAsync(async (_, captured) =>
        {
            if (_itemPageReader is not IClientListItemPositionService writer)
                throw new InvalidOperationException("The cloud list-item writer is unavailable.");
            await writer.MoveOneStepAsync(captured.WorkspaceId, captured.ListId, item.Id, direction,
                ItemPages.CollectionVersion ?? string.Empty, captured.Account, _catalogLifetime.Token);
            return new() { Success = true };
        }, _ => throw new InvalidOperationException("A cloud move cannot change data mode."),
            () => StatusText = "Item moved.", "Could not move the item. Refresh the list and inspect its order.");
        if (outcome == Models.ListMutationOutcome.Applied && Current())
        {
            await ResetAndLoadItemsAsync();
            if (Current()) StatusText = "Item moved.";
        }
    }
}
