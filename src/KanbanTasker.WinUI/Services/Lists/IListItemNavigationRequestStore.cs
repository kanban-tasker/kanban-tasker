namespace KanbanTasker.WinUI.Services.Lists;

public sealed record ListItemNavigationRequest(int ListId, int ItemId);

public interface IListItemNavigationRequestStore
{
    void Set(int listId, int itemId);

    ListItemNavigationRequest? Take();
}
