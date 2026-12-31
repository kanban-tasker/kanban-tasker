using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class ListsViewModel
{
    private readonly IClientListItemPageReader? _itemPageReader;
    private readonly IBackendSessionService? _pageSession;
    private CancellationTokenSource? _itemSearchDelay;
    private ListItemQueryOwner? _itemQuery;
    private readonly DiscoveryPageWindow _itemWindow = new();
    private ListItemQueryOwner? _itemWindowOwner;
    private (int? Workspace, int? Account, long Generation, bool Cloud)? _sessionOwner;
    private sealed record ListItemQueryOwner(ClientBillingAccountContext Account, int WorkspaceId, int ListId, string Query, bool Completed);

    public event EventHandler? ListItemWindowChanged;
    public long ListItemViewportGeneration => _itemWindow.Generation;
    public int? ListItemViewportAnchorId => _itemWindow.VisibleId;
    public void RememberVisibleItem(int? id)
    {
        if (_itemWindowOwner == CaptureItemQuery() && ItemPages.Items.Any(item => item.Id == id))
            _itemWindow.RememberVisible(id);
    }

    public ReversibleTaskWindowCollection<TaskListItemDto> ItemPages { get; } = new(item => item.Id,
        page => page.CollectionVersion == "legacy");
    public IAsyncRelayCommand LoadMoreItemsCommand { get; private set; } = null!;
    public IAsyncRelayCommand PreviousItemsCommand { get; private set; } = null!;
    public IAsyncRelayCommand RefreshItemPagesCommand { get; private set; } = null!;
    public IAsyncRelayCommand StartOfItemsCommand { get; private set; } = null!;
    public bool UsesItemPaging => _itemPageReader?.IsCloudMode == true && _pageSession is not null;

    private void InitializeItemPaging()
    {
        _sessionOwner = CurrentEditorOwnership();
        LoadMoreItemsCommand = new AsyncRelayCommand(LoadMoreItemsAsync, () => ItemPages.CanLoadMore);
        PreviousItemsCommand = new AsyncRelayCommand(() => LoadItemWindowAsync(previous: true), () => ItemPages.CanLoadPrevious);
        RefreshItemPagesCommand = new AsyncRelayCommand(async () =>
        {
            if (ItemPages.IsAccessDenied) _itemWindow.Reset();
            await ResetAndLoadItemsAsync();
        }, () => !ItemPages.IsLoading);
        StartOfItemsCommand = new AsyncRelayCommand(async () =>
        {
            _itemWindow.Reset();
            await ResetAndLoadItemsAsync();
        }, () => !ItemPages.IsLoading);
        ItemPages.PropertyChanged += (_, _) =>
        {
            LoadMoreItemsCommand.NotifyCanExecuteChanged();
            PreviousItemsCommand.NotifyCanExecuteChanged();
            RefreshItemPagesCommand.NotifyCanExecuteChanged();
            StartOfItemsCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(VisibleItemCountText));
            OnPropertyChanged(nameof(ShowListItemsEmptyState));
        };
        if (_pageSession is not null) _pageSession.SessionChanged += ItemSessionChanged;
    }

    private ListItemQueryOwner? CaptureItemQuery() => UsesItemPaging && CurrentWorkspaceId is int workspace && CurrentList is { } list
        ? new(new(_pageSession!.GetRememberedUser()?.Id, _pageSession.AuthenticationGeneration), workspace, list.Id, SearchQuery.Trim(), ShowCompleted)
        : null;

    private bool IsListReadOwnerCurrent(ClientBillingAccountContext account, int? workspace) => UsesItemPaging
        && CurrentWorkspaceId == workspace && _pageSession!.GetRememberedUser()?.Id == account.AccountId
        && _pageSession.AuthenticationGeneration == account.AuthenticationGeneration;

    private void ItemSessionChanged(object? sender, BackendSessionChangedEventArgs args)
    {
        var current = CurrentEditorOwnership();
        if (_sessionOwner == current && (_itemQuery is null || _itemQuery == CaptureItemQuery())
            && (_catalogOwner is null || _catalogOwner == CaptureCatalogOwner())) return;
        _sessionOwner = current;
        Interlocked.Increment(ref _refreshTagCatalogVersion);
        _tagColors.Clear();
        _editorItemTagColors.Clear();
        ClearItemPaging();
        ClearCatalogPaging();
        SetMutationUncertain(false);
        Lists.Clear();
        CurrentList = null;
        CloseEditor();
        LoadErrorMessage = string.Empty;
        StatusText = string.Empty;
        _pendingPlanLimit = null;
        OnPropertyChanged(nameof(HasPendingPlanLimit));
        _hasLoaded = false;
    }

    private void ClearItemPaging()
    {
        _itemSearchDelay?.Cancel();
        _itemQuery = null;
        _itemWindowOwner = null;
        _itemWindow.Reset();
        ItemPages.Clear();
        _visibleItems.Clear();
        ItemGroups.Clear();
        VisibleItemCount = 0;
    }

    private async Task QueueItemSearchAsync()
    {
        if (!UsesItemPaging) { await RefreshItemsAsync(); return; }
        var delay = new CancellationTokenSource();
        Interlocked.Exchange(ref _itemSearchDelay, delay)?.Cancel();
        ItemPages.Clear();
        _visibleItems.Clear();
        ItemGroups.Clear();
        VisibleItemCount = 0;
        try
        {
            await Task.Delay(250, delay.Token);
            if (!delay.IsCancellationRequested && ReferenceEquals(_itemSearchDelay, delay))
                await ResetAndLoadItemsAsync();
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested) { }
        finally
        {
            Interlocked.CompareExchange(ref _itemSearchDelay, null, delay);
            delay.Dispose();
        }
    }

    private async Task ResetAndLoadItemsAsync()
    {
        if (_catalogDisposed) return;
        _itemSearchDelay?.Cancel();
        var query = CaptureItemQuery();
        if (query is null) { ClearItemPaging(); return; }
        if (_itemWindowOwner != query) _itemWindow.Reset();
        _itemWindowOwner = query;
        if (_itemQuery?.WorkspaceId != query.WorkspaceId || _itemQuery?.ListId != query.ListId || _itemQuery?.Account != query.Account)
        {
            _visibleItems.Clear();
            ItemGroups.Clear();
            VisibleItemCount = 0;
        }
        _itemQuery = query;
        var anchor = _itemWindow.Capture(null);
        ItemPages.Reset((request, token) => _itemPageReader!.ReadAsync(query.WorkspaceId, query.ListId,
            new TaskListItemSearchOptions { Query = query.Query, IncludeCompleted = query.Completed },
            new PageRequest { Cursor = request.Cursor }, query.Account, token,
            request.AnchorTaskId, request.BeforeTaskId), () => CaptureItemQuery() == query,
            () => new(_itemWindow.VisibleId, new HashSet<int>()), origin: anchor);
        await LoadMoreItemsAsync();
    }

    private Task LoadMoreItemsAsync() => LoadItemWindowAsync(previous: false);

    private async Task LoadItemWindowAsync(bool previous)
    {
        var query = _itemQuery;
        if (previous) await ItemPages.LoadPreviousAsync();
        else await ItemPages.LoadMoreAsync();

        if (_catalogDisposed) return;
        if (CaptureItemQuery() == query)
        {
            await ItemPages.RecoverChangedWindowAsync();
        }

        if (_catalogDisposed || query is null || CaptureItemQuery() != query || query.Account.AccountId is not int accountId) return;
        try
        {
            _pageSession!.CommitAccountState(accountId, query.Account.AuthenticationGeneration, () =>
            {
                if (CaptureItemQuery() != query) throw new OperationCanceledException();
                _visibleItems.Clear();
                _visibleItems.AddRange(ItemPages.Items);
                RebuildItemGroups();
                OnPropertyChanged(nameof(VisibleItemCountText));
            });
            await RefreshTagCatalogCoreAsync();
            if (_catalogDisposed) return;
            if (CaptureItemQuery() == query)
                _pageSession.CommitAccountState(accountId, query.Account.AuthenticationGeneration, RebuildItemGroups);
            if (CaptureItemQuery() == query && _itemWindow.Publish(ItemPages.CollectionVersion, ItemPages.Items.FirstOrDefault()?.Id))
                ListItemWindowChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) when (CaptureItemQuery() != query)
        {
            if (_itemQuery == query) ClearItemPaging();
        }
    }

    public void Dispose()
    {
        _itemSearchDelay?.Cancel();
        ItemPages.Dispose();
        DisposeCatalogPaging();
        if (_pageSession is not null) _pageSession.SessionChanged -= ItemSessionChanged;
    }

    private void ReconcilePagedItemGroups(IReadOnlyList<ListItemGroup> incoming)
    {
        for (var index = 0; index < incoming.Count; index++)
        {
            var next = incoming[index];
            var existing = ItemGroups.FirstOrDefault(group => group.Title == next.Title);
            if (existing is null) ItemGroups.Insert(index, next);
            else
            {
                var oldIndex = ItemGroups.IndexOf(existing);
                if (oldIndex != index) ItemGroups.Move(oldIndex, index);
                ReconcilePagedItemCards(existing, next);
            }
        }
        while (ItemGroups.Count > incoming.Count) ItemGroups.RemoveAt(ItemGroups.Count - 1);
    }

    private static void ReconcilePagedItemCards(ListItemGroup current, ListItemGroup next)
    {
        for (var index = 0; index < next.Items.Count; index++)
        {
            var card = next.Items[index];
            var existing = current.Items.FirstOrDefault(item => item.Item.Id == card.Item.Id);
            var oldIndex = existing is null ? -1 : current.Items.IndexOf(existing);
            if (oldIndex >= 0 && oldIndex != index) current.Items.Move(oldIndex, index);
            if (existing is not null)
            {
                if (existing.CanReuseFor(card)) continue;
                if (existing.AreAllTagsShown) card.ToggleTagExpansion();
            }
            if (index < current.Items.Count) current.Items[index] = card;
            else current.Items.Add(card);
        }
        while (current.Items.Count > next.Items.Count) current.Items.RemoveAt(current.Items.Count - 1);
    }
}
