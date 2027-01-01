using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class ListsViewModel
{
    private sealed record CatalogOwner(ClientBillingAccountContext Account, int WorkspaceId, string Query);

    private CatalogOwner? _catalogOwner;
    private bool _usesCatalogPaging;
    private bool _catalogCapabilityConfirmed;
    private bool _catalogDisposed;
    private string _catalogQuery = string.Empty;
    private CancellationTokenSource? _catalogSearchDelay;
    private CancellationTokenSource? _listSelectionRequest;
    private readonly CancellationTokenSource _catalogLifetime = new();
    private long _listSelectionGeneration;
    private readonly DiscoveryPageWindow _catalogWindow = new();
    private CatalogOwner? _catalogWindowOwner;

    public event EventHandler? ListCatalogWindowChanged;
    public long ListCatalogViewportGeneration => _catalogWindow.Generation;
    public void RememberVisibleList(int? id)
    {
        if (_catalogWindowOwner == CaptureCatalogOwner() && CatalogPages.Items.Any(item => item.Id == id))
            _catalogWindow.RememberVisible(id);
    }

    public ReversibleTaskWindowCollection<TaskListSummaryDto> CatalogPages { get; } = new(list => list.Id);
    public int? VisibleListId => _catalogWindow.VisibleId;
    public IAsyncRelayCommand LoadMoreListsCommand { get; private set; } = null!;
    public IAsyncRelayCommand PreviousListsCommand { get; private set; } = null!;
    public IAsyncRelayCommand RefreshListCatalogCommand { get; private set; } = null!;
    public IAsyncRelayCommand StartOfListsCommand { get; private set; } = null!;
    public bool UsesCatalogPaging => _usesCatalogPaging;
    public bool UsesLegacyListCatalog => !UsesCatalogPaging;
    private int ActiveListCount => UsesCatalogPaging && CatalogPages.Counts is { } counts
        ? (int)Math.Min(counts.ActiveCount, int.MaxValue - 1)
        : Lists.Count;
    public TaskListSummaryDto? CurrentCatalogEntry => CatalogPages.Items.FirstOrDefault(list => list.Id == CurrentList?.Id);
    public string CatalogCountText => CatalogPages.TotalCount is long total
        ? $"{(CatalogPages.IsAnchoredWindow ? "Window: showing" : "Showing")} {CatalogPages.Items.Count:N0} of {total:N0} matching lists"
        : $"{CatalogPages.Items.Count:N0} lists loaded";

    public string CatalogQuery
    {
        get => _catalogQuery;
        set
        {
            if (!SetProperty(ref _catalogQuery, value)) return;

            OnPropertyChanged(nameof(ListsEmptyTitle));
            OnPropertyChanged(nameof(ListsEmptyDescription));
            _ = UiTask.ObserveAsync(QueueCatalogSearchAsync());
        }
    }

    private IClientListCatalogReader? CatalogReader => _itemPageReader as IClientListCatalogReader;

    private void InitializeCatalogPaging()
    {
        LoadMoreListsCommand = new AsyncRelayCommand(LoadMoreListsAsync, () => CatalogPages.CanLoadMore);
        PreviousListsCommand = new AsyncRelayCommand(() => LoadCatalogWindowAsync(previous: true), () => CatalogPages.CanLoadPrevious);
        RefreshListCatalogCommand = new AsyncRelayCommand(RefreshCatalogAsync, () => !CatalogPages.IsLoading);
        StartOfListsCommand = new AsyncRelayCommand(async () =>
        {
            _catalogWindow.Reset();
            await RefreshCatalogAsync();
        }, () => !CatalogPages.IsLoading);
        CatalogPages.PropertyChanged += (_, _) =>
        {
            LoadMoreListsCommand.NotifyCanExecuteChanged();
            PreviousListsCommand.NotifyCanExecuteChanged();
            RefreshListCatalogCommand.NotifyCanExecuteChanged();
            StartOfListsCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CatalogCountText));
            OnPropertyChanged(nameof(ShowListsEmptyState));
            OnPropertyChanged(nameof(CurrentCatalogEntry));
        };
    }

    private CatalogOwner? CaptureCatalogOwner() => !_catalogDisposed && UsesItemPaging && CurrentWorkspaceId is int workspaceId
        ? new(new(_pageSession!.GetRememberedUser()?.Id, _pageSession.AuthenticationGeneration), workspaceId, CatalogQuery.Trim())
        : null;

    private async Task<bool> TryLoadListCatalogAsync()
    {
        if (_catalogDisposed) return true;
        if (CatalogReader is null || CaptureCatalogOwner() is not { } owner)
        {
            // An empty Local view has no previous selection to invalidate on first load.
            if (_catalogOwner is not null || UsesCatalogPaging || CurrentList is not null)
                ClearCatalogPaging();
            SetCatalogPaging(false);
            return false;
        }
        if (_catalogOwner is not null && (_catalogOwner.WorkspaceId != owner.WorkspaceId || _catalogOwner.Account != owner.Account))
        {
            ClearItemPaging();
            Lists.Clear();
            CurrentList = null;
            CloseEditor();
        }
        _catalogOwner = owner;
        _catalogCapabilityConfirmed = false;
        var initialInteraction = CaptureInteractionContext();
        bool supported;
        try
        {
            supported = await CatalogReader.SupportsCatalogAsync(owner.WorkspaceId, owner.Account, _catalogLifetime.Token);
        }
        // A transport timeout is also an OperationCanceledException. Only ignore a superseded load.
        catch (OperationCanceledException) when (!IsInteractionCurrent(initialInteraction)) { return true; }
        catch (Exception)
        {
            if (CaptureCatalogOwner() == owner)
            {
                SetCatalogPaging(true);
                LoadErrorMessage = "Could not load lists. Refresh to try again.";
            }
            return true;
        }
        if (CaptureCatalogOwner() != owner) return true;
        SetCatalogPaging(supported);
        _catalogCapabilityConfirmed = supported;
        if (!supported) return false;
        await ResetListCatalogAsync();
        if (CaptureCatalogOwner() != owner || CatalogPages.HasError) return true;
        // Keep the selected list and its editor, even when search places it outside the catalog page.
        if (CurrentList is null && !IsEditorOpen && _listSelectionRequest is null && IsInteractionCurrent(initialInteraction)
            && CatalogPages.Items.FirstOrDefault() is { } first)
            await SelectCatalogListCoreAsync(first.Id, initialSelection: true);
        else
            await RefreshItemsAsync();
        return true;
    }

    private void SetCatalogPaging(bool value)
    {
        if (!SetProperty(ref _usesCatalogPaging, value, nameof(UsesCatalogPaging))) return;
        OnPropertyChanged(nameof(UsesLegacyListCatalog));
        OnPropertyChanged(nameof(ShowListsEmptyState));
    }

    private async Task QueueCatalogSearchAsync()
    {
        if (!UsesCatalogPaging || !_catalogCapabilityConfirmed) return;
        var delay = new CancellationTokenSource();
        Interlocked.Exchange(ref _catalogSearchDelay, delay)?.Cancel();
        CatalogPages.Clear();
        try
        {
            await Task.Delay(250, delay.Token);
            if (!delay.IsCancellationRequested && ReferenceEquals(_catalogSearchDelay, delay))
                await ResetListCatalogAsync();
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested) { }
        finally
        {
            Interlocked.CompareExchange(ref _catalogSearchDelay, null, delay);
            delay.Dispose();
        }
    }

    private async Task ResetListCatalogAsync()
    {
        _catalogSearchDelay?.Cancel();
        if (!UsesCatalogPaging || !_catalogCapabilityConfirmed || CaptureCatalogOwner() is not { } owner) return;
        if (_catalogWindowOwner != owner) _catalogWindow.Reset();
        _catalogWindowOwner = owner;
        _catalogOwner = owner;
        var anchor = _catalogWindow.Capture(null);
        CatalogPages.Reset((request, token) => CatalogReader!.ReadCatalogAsync(owner.WorkspaceId,
            new DiscoveryPageFilters { Query = owner.Query, Archive = "active" },
            new PageRequest { Cursor = request.Cursor }, owner.Account, token,
            request.AnchorTaskId, request.BeforeTaskId),
            () => CaptureCatalogOwner() == owner,
            () => new(_catalogWindow.VisibleId, new HashSet<int>()), origin: anchor);
        await LoadMoreListsAsync();
    }

    private Task LoadMoreListsAsync() => LoadCatalogWindowAsync(previous: false);

    private async Task LoadCatalogWindowAsync(bool previous)
    {
        if (previous) await CatalogPages.LoadPreviousAsync();
        else await CatalogPages.LoadMoreAsync();

        if (_catalogWindowOwner == CaptureCatalogOwner())
        {
            await CatalogPages.RecoverChangedWindowAsync();
        }

        if (_catalogWindowOwner == CaptureCatalogOwner()
            && _catalogWindow.Publish(CatalogPages.CollectionVersion, CatalogPages.Items.FirstOrDefault()?.Id))
            ListCatalogWindowChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task RefreshCatalogAsync()
    {
        if (CatalogPages.IsAccessDenied) _catalogWindow.Reset();

        if (_catalogCapabilityConfirmed) await ResetListCatalogAsync();
        else await TryLoadListCatalogAsync();
    }

    private async Task RefreshCatalogAfterMutationAsync()
    {
        if (!UsesCatalogPaging) return;
        await ResetListCatalogAsync();
        if (CurrentList is null && CatalogPages.Items.FirstOrDefault() is { } first)
            await SelectCatalogListCoreAsync(first.Id, initialSelection: false);
    }

    // Clicking even the selected row would advance the generation and discard a pending save receipt.
    public bool CanSelectCatalogList => !IsBusy || _busyReading;

    public Task<bool> SelectCatalogListAsync(int listId) =>
        CanSelectCatalogList ? SelectCatalogListCoreAsync(listId, initialSelection: false) : Task.FromResult(false);

    private async Task<bool> SelectCatalogListCoreAsync(int listId, bool initialSelection)
    {
        if (!UsesCatalogPaging || !_catalogCapabilityConfirmed || CaptureCatalogOwner() is not { } owner || CatalogReader is null) return false;
        // Initial hydration belongs to the current visit. Only an explicit choice supersedes its link.
        if (!initialSelection) _listSelectionGeneration++;
        var generation = _listSelectionGeneration;
        var editorGeneration = _editorGeneration;
        var request = CancellationTokenSource.CreateLinkedTokenSource(_catalogLifetime.Token);
        Interlocked.Exchange(ref _listSelectionRequest, request)?.Cancel();
        try
        {
            var metadata = await CatalogReader.ReadMetadataAsync(owner.WorkspaceId, listId, owner.Account, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (!IsListReadOwnerCurrent(owner.Account, owner.WorkspaceId) || generation != _listSelectionGeneration
                || editorGeneration != _editorGeneration) return false;
            if (metadata.Id != listId || metadata.WorkspaceId != owner.WorkspaceId || metadata.ArchivedAt is not null) return false;
            LoadErrorMessage = string.Empty;
            _pageSession!.CommitAccountState(owner.Account.AccountId!.Value, owner.Account.AuthenticationGeneration, () =>
            {
                if (generation != _listSelectionGeneration || editorGeneration != _editorGeneration) throw new OperationCanceledException();
                if (CurrentList?.Id == listId) return; // Do not replace an in-progress editor draft.
                // Hydrating the first row on entry must not invalidate this visit's pending item link.
                if (!initialSelection) CloseEditor();
                Lists.Clear();
                var detail = ToEditableList(metadata);
                Lists.Add(detail);
                _suppressItemRefresh = true;
                try { CurrentList = detail; }
                finally { _suppressItemRefresh = false; }
            });
            var selection = CaptureInteractionContext();
            await RefreshItemsAsync();
            return IsInteractionCurrent(selection);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { return false; }
        catch (Exception)
        {
            if (IsListReadOwnerCurrent(owner.Account, owner.WorkspaceId) && generation == _listSelectionGeneration
                && editorGeneration == _editorGeneration)
                LoadErrorMessage = "Could not open this list. Try again.";
            return false;
        }
        finally
        {
            Interlocked.CompareExchange(ref _listSelectionRequest, null, request);
            request.Dispose();
            if (generation == _listSelectionGeneration) OnPropertyChanged(nameof(CurrentCatalogEntry));
        }
    }

    private static TaskListDto ToEditableList(TaskListMetadataDto metadata) => new()
    {
        Id = metadata.Id,
        WorkspaceId = metadata.WorkspaceId,
        Name = metadata.Name,
        Notes = metadata.Notes,
        ColorHex = metadata.ColorHex,
        IconKey = metadata.IconKey,
        SortOrder = metadata.SortOrder,
        CreatedAt = metadata.CreatedAt,
        UpdatedAt = metadata.UpdatedAt,
        ArchivedAt = metadata.ArchivedAt
    };

    private void ClearCatalogPaging()
    {
        _listSelectionGeneration++;
        _listSelectionRequest?.Cancel();
        _catalogSearchDelay?.Cancel();
        _catalogOwner = null;
        _catalogWindowOwner = null;
        _catalogWindow.Reset();
        _catalogCapabilityConfirmed = false;
        CatalogPages.Clear();
    }

    private void DisposeCatalogPaging()
    {
        if (_catalogDisposed) return;
        _catalogDisposed = true;
        _listSelectionGeneration++;
        _catalogSearchDelay?.Cancel();
        _listSelectionRequest?.Cancel();
        _catalogLifetime.Cancel();
        _catalogLifetime.Dispose();
        CatalogPages.Dispose();
    }
}
