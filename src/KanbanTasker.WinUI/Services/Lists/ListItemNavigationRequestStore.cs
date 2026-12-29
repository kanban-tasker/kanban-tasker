namespace KanbanTasker.WinUI.Services.Lists;

public sealed class ListItemNavigationRequestStore : IListItemNavigationRequestStore
{
    private ListItemNavigationRequest? _pendingRequest;

    public void Set(int listId, int itemId)
    {
        _pendingRequest = new ListItemNavigationRequest(listId, itemId);
    }

    public ListItemNavigationRequest? Take()
    {
        var request = _pendingRequest;
        _pendingRequest = null;
        return request;
    }
}
