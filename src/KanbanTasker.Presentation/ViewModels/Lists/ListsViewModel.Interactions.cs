using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class ListsViewModel
{
    private readonly Guid _interactionViewId = Guid.NewGuid();

    public ListInteractionContext CaptureInteractionContext()
    {
        var owner = CurrentEditorOwnership();
        return new(_interactionViewId, owner.Workspace, owner.Account, owner.Generation, owner.Cloud,
            _listSelectionGeneration, _editorGeneration, CurrentList?.Id, EditorMode,
            IsListEditor ? _editorListId : null, IsItemEditor ? _editorItem?.Id : null);
    }

    public bool IsInteractionCurrent(ListInteractionContext context) =>
        !_catalogDisposed && context == CaptureInteractionContext();

    public bool TryOpenItemEditor(ListItemSelection selection)
    {
        if (IsBusy || !IsInteractionCurrent(selection.Context) || selection.Item.Id <= 0
            || selection.Item.ListId != selection.Context.ListId) return false;
        OpenItemEditor(selection.Item);
        return true;
    }

    public bool TryApplyEditorItemTags(ListInteractionContext context, IEnumerable<TaskTagDto> tags)
    {
        if (!IsInteractionCurrent(context) || !IsItemEditor || !IsEditorOpen || !IsEditorOwnershipCurrent()) return false;
        ApplyEditorItemTags(tags);
        return true;
    }

    public Task ArchiveEditorAsync(ListInteractionContext context) =>
        IsInteractionCurrent(context) && CanArchiveEditor() ? ArchiveEditorAsync() : Task.CompletedTask;

    public Task<ListMutationOutcome> ArchiveItemAsync(ListInteractionContext context, int listId, int itemId) =>
        IsInteractionCurrent(context) && context.ListId == listId && itemId > 0
            ? ArchiveItemAsync(new TaskListItemDto { Id = itemId, ListId = listId })
            : Task.FromResult(ListMutationOutcome.OwnershipChanged);
}
