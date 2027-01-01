using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;
using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Threading;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class ListsViewModel : Observable, IDisposable
{
    private const string DefaultListColorHex = "#0C66E4";
    private static readonly TimeSpan DefaultItemDueTime = TimeSpan.FromHours(17);

    private readonly IListServices _listServices;
    private readonly TimeZoneInfo _editorTimeZone;
    private DateTimeOffset? _originalEditorDueAt;
    private bool _editorDueTimeChanged;
    private readonly IBoardServices _boardServices;
    private readonly IWorkspaceSelectionService _workspaceSelectionService;
    private readonly IWorkspaceTagCatalogService _workspaceTagCatalogService;
    private readonly Dictionary<string, string> _tagColors = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<TaskListItemDto> _visibleItems = [];
    private TaskListDto? _currentList;
    private string _selectedListName = string.Empty;
    private string _selectedListNotes = string.Empty;
    private string _selectedListColorHex = DefaultListColorHex;
    private string _newItemTitle = string.Empty;
    private long _newItemTitleVersion;
    private string _searchQuery = string.Empty;
    private string _statusText = "Create a list to start adding checklist items.";
    private string _loadErrorMessage = string.Empty;
    private bool _showCompleted = true;
    private bool _groupByDueDate = true;
    private bool _hasLoaded;
    private bool _isBusy;
    private bool _isLoading;
    private bool _isEditorOpen;
    private bool _editorInputsEnabled = true;
    private string _editorMode = "None";
    private int _editorListId;
    private string _editorListName = string.Empty;
    private string _editorListNotes = string.Empty;
    private string _editorListColorHex = DefaultListColorHex;
    private TaskListItemDto? _editorItem;
    private ListItemSelection? _savedItemDuringRefresh;
    private string _editorItemTitle = string.Empty;
    private string _editorItemNotes = string.Empty;
    private string _editorItemTags = string.Empty;
    private readonly Dictionary<string, string> _editorItemTagColors = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? _editorItemDueDate;
    private TimeSpan _editorItemDueTime = DefaultItemDueTime;
    private string _editorItemRecurrenceKind = "None";
    private double _editorItemRecurrenceInterval = 1;
    private bool _editorItemIsCompleted;
    private int _visibleItemCount;
    private int _refreshItemsVersion;
    private Task _localItemRead = Task.CompletedTask;
    private bool _suppressItemRefresh;
    private int _refreshTagCatalogVersion;
    private int? _tagCatalogWorkspaceId;
    private PlanLimitRequest? _pendingPlanLimit;

    public ListsViewModel(
        IListServices listServices,
        IBoardServices boardServices,
        IWorkspaceSelectionService workspaceSelectionService,
        IWorkspaceTagCatalogService workspaceTagCatalogService,
        IClientListItemPageReader? itemPageReader = null,
        IBackendSessionService? backendSession = null,
        TimeZoneInfo? editorTimeZone = null)
    {
        _editorTimeZone = editorTimeZone ?? TimeZoneInfo.Local;
        _listServices = listServices;
        _boardServices = boardServices;
        _workspaceSelectionService = workspaceSelectionService;
        _workspaceTagCatalogService = workspaceTagCatalogService;
        _itemPageReader = itemPageReader;
        _pageSession = backendSession;
        InitializeItemPaging();
        InitializeCatalogPaging();
        LoadedCommand = new AsyncRelayCommand(InitializeAsync);
        CreateListCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(OpenNewListEditor, () => !IsBusy);
        SaveCurrentListCommand = new AsyncRelayCommand(SaveCurrentListAsync, CanSaveCurrentList);
        ArchiveCurrentListCommand = new AsyncRelayCommand(ArchiveCurrentListAsync, () => CurrentList != null && !IsBusy);
        AddItemCommand = new AsyncRelayCommand(AddItemAsync, CanAddItem);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
        OpenListEditorCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(OpenCurrentListEditor, () => CurrentList != null && !IsBusy);
        OpenItemEditorCommand = new CommunityToolkit.Mvvm.Input.RelayCommand<TaskListItemDto>(OpenItemEditor, CanEditVisibleCard);
        OpenNewItemEditorCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(OpenNewItemEditor, () => CurrentList != null && !IsBusy);
        CloseEditorCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(CloseEditor, () => !IsBusy);
        AcknowledgeMutationCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(() =>
        {
            SetMutationUncertain(false);
            StatusText = "Result checked. No change has been retried automatically.";
        }, () => HasUncertainMutation && !IsBusy);
        SaveEditorCommand = new AsyncRelayCommand(SaveEditorAsync, CanSaveEditor);
        ArchiveEditorCommand = new AsyncRelayCommand(ArchiveEditorAsync, CanArchiveEditor);
        ConvertEditorItemCommand = new AsyncRelayCommand(ConvertEditorItemAsync, CanConvertEditorItem);
        Lists.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ShowListsEmptyState));
        ItemGroups.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ShowListItemsEmptyState));
    }

    public ICommand LoadedCommand { get; }
    public ICommand CreateListCommand { get; }
    public ICommand SaveCurrentListCommand { get; }
    public ICommand ArchiveCurrentListCommand { get; }
    public ICommand AddItemCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand OpenListEditorCommand { get; }
    public ICommand OpenItemEditorCommand { get; }
    public ICommand OpenNewItemEditorCommand { get; }
    public ICommand CloseEditorCommand { get; }
    public ICommand AcknowledgeMutationCommand { get; }
    public ICommand SaveEditorCommand { get; }
    public ICommand ArchiveEditorCommand { get; }
    public ICommand ConvertEditorItemCommand { get; }

    public ObservableCollection<TaskListDto> Lists { get; } = [];
    public ObservableCollection<ListItemGroup> ItemGroups { get; } = [];
    public ObservableCollection<string> RecurrenceKinds { get; } = ["None", "Daily", "Weekly", "Monthly"];

    public int? CurrentWorkspaceId => _workspaceSelectionService.CurrentWorkspaceId;

    public PlanLimitRequest? TakePendingPlanLimit()
    {
        var request = _pendingPlanLimit;
        _pendingPlanLimit = null;
        OnPropertyChanged(nameof(HasPendingPlanLimit));
        return request;
    }

    public bool HasPendingPlanLimit => _pendingPlanLimit != null;

    public TaskListDto? CurrentList
    {
        get => _currentList;
        set
        {
            if (SetProperty(ref _currentList, value))
            {
                // Returning to the same list is a new selection. Initial hydration keeps the pending link.
                if (!UsesCatalogPaging && !_suppressItemRefresh) _listSelectionGeneration++;
                OnPropertyChanged(nameof(IsListSelected));
                OnPropertyChanged(nameof(ShowNoListSelectedState));
                OnPropertyChanged(nameof(ShowListItemsEmptyState));
                OnPropertyChanged(nameof(SelectedListTitle));
                OnPropertyChanged(nameof(SelectedListSubtitle));
                OnPropertyChanged(nameof(SelectedListColor));
                OnPropertyChanged(nameof(CurrentCatalogEntry));
                LoadSelectedListDraft();
                NotifyCommandStates();
                if (!_suppressItemRefresh) _ = RefreshItemsAsync();
            }
        }
    }

    public string SelectedListName
    {
        get => _selectedListName;
        set
        {
            if (SetProperty(ref _selectedListName, value))
            {
                ((AsyncRelayCommand)SaveCurrentListCommand).NotifyCanExecuteChanged();
            }
        }
    }

    public string SelectedListNotes
    {
        get => _selectedListNotes;
        set => SetProperty(ref _selectedListNotes, value);
    }

    public string SelectedListColorHex
    {
        get => _selectedListColorHex;
        set => SetProperty(ref _selectedListColorHex, NormalizeColorHex(value));
    }

    public string NewItemTitle
    {
        get => _newItemTitle;
        set
        {
            if (SetProperty(ref _newItemTitle, value))
            {
                _newItemTitleVersion++;
                ((AsyncRelayCommand)AddItemCommand).NotifyCanExecuteChanged();
            }
        }
    }

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value))
            {
                _ = UiTask.ObserveAsync(QueueItemSearchAsync());
            }
        }
    }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public string LoadErrorMessage
    {
        get => _loadErrorMessage;
        private set
        {
            if (SetProperty(ref _loadErrorMessage, value))
            {
                OnPropertyChanged(nameof(HasLoadError));
            }
        }
    }

    public bool HasLoadError => !string.IsNullOrWhiteSpace(LoadErrorMessage);

    public bool ShowCompleted
    {
        get => _showCompleted;
        set
        {
            if (SetProperty(ref _showCompleted, value))
            {
                _ = RefreshItemsAsync();
            }
        }
    }

    public bool GroupByDueDate
    {
        get => _groupByDueDate;
        set
        {
            if (SetProperty(ref _groupByDueDate, value))
            {
                _ = RefreshItemsAsync();
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanSelectCatalogList));
                NotifyCommandStates();
            }
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(ShowListsEmptyState));
                OnPropertyChanged(nameof(ShowNoListSelectedState));
                OnPropertyChanged(nameof(ShowListItemsEmptyState));
            }
        }
    }

    public bool ShowListsEmptyState => !IsLoading && (UsesCatalogPaging
        ? CatalogPages.IsComplete && CatalogPages.Items.Count == 0
        : Lists.Count == 0);

    public string ListsEmptyTitle => UsesCatalogPaging && !string.IsNullOrWhiteSpace(CatalogQuery)
        ? "No matching lists" : "No lists yet";

    public string ListsEmptyDescription => UsesCatalogPaging && !string.IsNullOrWhiteSpace(CatalogQuery)
        ? "Try another search." : "Create your first checklist.";

    public bool ShowListItemsEmptyState => !IsLoading && CurrentList != null && ItemGroups.Count == 0
        && (!UsesItemPaging || ItemPages.IsComplete);

    public bool IsListSelected => CurrentList != null;

    public bool ShowNoListSelectedState => !IsLoading && CurrentList == null;

    public string SelectedListTitle => CurrentList?.Name ?? "No list selected";

    public string SelectedListSubtitle => CurrentList == null
        ? "Create or select a list to start grouping lightweight work."
        : string.IsNullOrWhiteSpace(CurrentList.Notes) ? "Checklist workspace" : CurrentList.Notes;

    public string SelectedListColor => NormalizeColorHex(CurrentList?.ColorHex);

    public bool EditorInputsEnabled
    {
        get => _editorInputsEnabled;
        private set => SetProperty(ref _editorInputsEnabled, value);
    }

    public bool IsEditorOpen
    {
        get => _isEditorOpen;
        set
        {
            if (value) _editorOwnership = CurrentEditorOwnership();
            else EditorInputsEnabled = true;
            SetProperty(ref _isEditorOpen, value);
        }
    }

    public string EditorMode
    {
        get => _editorMode;
        private set
        {
            if (SetProperty(ref _editorMode, value))
            {
                OnPropertyChanged(nameof(IsListEditor));
                OnPropertyChanged(nameof(IsItemEditor));
                OnPropertyChanged(nameof(EditorTitle));
                OnPropertyChanged(nameof(EditorSubtitle));
                NotifyEditorCommandStates();
            }
        }
    }

    public bool IsListEditor => EditorMode == "List";

    public bool IsItemEditor => EditorMode == "Item";

    public string EditorTitle => IsListEditor
        ? (_editorListId == 0 ? "New list" : "List details")
        : (_editorItem?.Id > 0 ? "Item details" : "New item");

    public string EditorSubtitle => IsListEditor
        ? "Name, context, and accent color"
        : CurrentList?.Name ?? "Checklist item";

    public string EditorListName
    {
        get => _editorListName;
        set
        {
            if (SetProperty(ref _editorListName, value))
            {
                ((AsyncRelayCommand)SaveEditorCommand).NotifyCanExecuteChanged();
            }
        }
    }

    public string EditorListNotes
    {
        get => _editorListNotes;
        set => SetProperty(ref _editorListNotes, value);
    }

    public string EditorListColorHex
    {
        get => _editorListColorHex;
        set => SetProperty(ref _editorListColorHex, NormalizeColorHex(value));
    }

    public string EditorItemTitle
    {
        get => _editorItemTitle;
        set
        {
            if (SetProperty(ref _editorItemTitle, value))
            {
                ((AsyncRelayCommand)SaveEditorCommand).NotifyCanExecuteChanged();
            }
        }
    }

    public string EditorItemNotes
    {
        get => _editorItemNotes;
        set => SetProperty(ref _editorItemNotes, value);
    }

    public string EditorItemTags
    {
        get => _editorItemTags;
        private set
        {
            if (SetProperty(ref _editorItemTags, value))
            {
                OnPropertyChanged(nameof(EditorItemTagChips));
                OnPropertyChanged(nameof(HasEditorItemTags));
            }
        }
    }

    public IReadOnlyList<KanbanTagChip> EditorItemTagChips =>
        SplitTags(EditorItemTags)
            .Select(name => new KanbanTagChip
            {
                Name = name,
                ColorHex = _editorItemTagColors.GetValueOrDefault(name, "#E7F0FF")
            })
            .ToList();

    public bool HasEditorItemTags => EditorItemTagChips.Count > 0;

    public DateTimeOffset? EditorItemDueAt
    {
        get => CombineEditorItemDueAt();
        set => SetEditorItemDueAt(value);
    }

    public DateTimeOffset? EditorItemDueDate
    {
        get => _editorItemDueDate;
        set
        {
            if (SetProperty(ref _editorItemDueDate, value))
            {
                _editorDueTimeChanged = true;
                OnPropertyChanged(nameof(HasEditorItemDueDate));
                OnPropertyChanged(nameof(EditorItemDueAt));
            }
        }
    }

    public TimeSpan EditorItemDueTime
    {
        get => _editorItemDueTime;
        set
        {
            var normalized = value < TimeSpan.Zero || value >= TimeSpan.FromDays(1)
                ? DefaultItemDueTime
                : new TimeSpan(value.Hours, value.Minutes, 0);
            if (SetProperty(ref _editorItemDueTime, normalized))
            {
                _editorDueTimeChanged = true;
                OnPropertyChanged(nameof(EditorItemDueAt));
            }
        }
    }

    public bool HasEditorItemDueDate => EditorItemDueDate.HasValue;

    public string EditorItemRecurrenceKind
    {
        get => _editorItemRecurrenceKind;
        set => SetProperty(ref _editorItemRecurrenceKind, string.IsNullOrWhiteSpace(value) ? "None" : value);
    }

    public double EditorItemRecurrenceInterval
    {
        get => _editorItemRecurrenceInterval;
        set => SetProperty(ref _editorItemRecurrenceInterval, Math.Max(1, value));
    }

    public bool EditorItemIsCompleted
    {
        get => _editorItemIsCompleted;
        set => SetProperty(ref _editorItemIsCompleted, value);
    }

    public int VisibleItemCount
    {
        get => _visibleItemCount;
        private set
        {
            if (SetProperty(ref _visibleItemCount, value))
            {
                OnPropertyChanged(nameof(VisibleItemCountText));
            }
        }
    }

    public string VisibleItemCountText => UsesItemPaging && ItemPages.TotalCount is long count
        ? $"{(ItemPages.IsAnchoredWindow ? "Window: showing" : "Showing")} {VisibleItemCount:N0} of {count:N0} matching items"
        : VisibleItemCount == 1 ? "1 visible item" : $"{VisibleItemCount} visible items";

    public async Task<ListItemSelection?> InitializeForItemAsync(int listId, int itemId)
    {
        var owner = CurrentEditorOwnership();
        var filters = (SearchQuery.Trim(), ShowCompleted);
        var editorGeneration = _editorGeneration;
        var selectionGeneration = _listSelectionGeneration;
        await InitializeAsync();
        if (_catalogDisposed || owner != CurrentEditorOwnership() || editorGeneration != _editorGeneration)
            return null;
        if (filters != (SearchQuery.Trim(), ShowCompleted) || selectionGeneration != _listSelectionGeneration) return null;
        return await SelectListItemForOpenAsync(listId, itemId);
    }

    public async Task InitializeAsync()
    {
        if (_hasLoaded)
        {
            NotifyCommandStates();
            return;
        }

        _hasLoaded = true;
        await RefreshAsync();
        NotifyCommandStates();
    }

    public async Task RefreshAsync()
    {
        if (_catalogDisposed) return;
        var owner = UsesItemPaging ? new ClientBillingAccountContext(
            _pageSession!.GetRememberedUser()?.Id, _pageSession.AuthenticationGeneration) : null;
        var workspace = CurrentWorkspaceId;
        var localLists = owner is null ? CaptureLocalListServices() : null;
        bool CurrentRead() => !_catalogDisposed && workspace == CurrentWorkspaceId &&
            (owner is null ? !UsesItemPaging : IsListReadOwnerCurrent(owner, workspace));
        IsLoading = true;
        try
        {
            await RunBusyAsync(async () =>
            {
                LoadErrorMessage = string.Empty;
                if (owner is not null && workspace is not > 0)
                {
                    ShowWorkspaceSelectionRequired();
                    return;
                }

                await RefreshTagCatalogCoreAsync();
                if (!CurrentRead()) return;
                if (await TryLoadListCatalogAsync()) return;
                if (!CurrentRead()) return;
                var selectedId = CurrentList?.Id;
                Lists.Clear();
                var listsResult = owner is not null
                    ? new ExpectedCloudReadResult<IReadOnlyList<TaskListDto>>(
                        await (_itemPageReader as IClientListDetailReader ?? throw new InvalidOperationException("The owned list reader is unavailable."))
                            .ReadLegacyListsAsync(workspace!.Value, owner, _catalogLifetime.Token), null)
                    : await RunExpectedCloudReadAsync<IReadOnlyList<TaskListDto>>(() =>
                    {
                        if (!CurrentRead()) throw new OperationCanceledException();
                        return localLists!.GetLists(includeItems: false);
                    });
                if (!CurrentRead()) return;
                if (ApplyExpectedCloudLoadError(listsResult.ErrorMessage))
                {
                    Lists.Clear();
                    ItemGroups.Clear();
                    CurrentList = null;
                    VisibleItemCount = 0;
                    return;
                }

                foreach (var list in listsResult.Value ?? [])
                {
                    Lists.Add(list);
                }

                _suppressItemRefresh = true;
                try { CurrentList = Lists.FirstOrDefault(list => list.Id == selectedId) ?? Lists.FirstOrDefault(); }
                finally { _suppressItemRefresh = false; }
                await RefreshItemsAsync();
            }, isReadOnly: true);
        }
        catch (OperationCanceledException) when (!CurrentRead())
        {
            // Navigation or a workspace switch superseded this read.
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void ShowWorkspaceSelectionRequired()
    {
        ClearCatalogPaging();
        SetCatalogPaging(false);
        ClearItemPaging();
        Lists.Clear();
        _suppressItemRefresh = true;
        try { CurrentList = null; }
        finally { _suppressItemRefresh = false; }
        ApplyExpectedCloudLoadError("Select or create a cloud workspace, then refresh lists.");
    }

    public async Task CreateListAsync()
    {
        _pendingPlanLimit = null;
        await RunBusyAsync(async () =>
        {
            var nextNumber = ActiveListCount + 1;
            var saved = await SaveOwnedListAsync(new TaskListDto
            {
                Name = $"New List {nextNumber}",
                Notes = "Grouped checklist",
                ColorHex = DefaultListColorHex,
                IconKey = "List"
            }, (result, select) =>
            {
                if (result.Success)
                    PublishSavedList(result.Entity, select, "New list created. Rename it when you are ready.");
                else ApplyMutationFailure(result, "Unable to create list.");
            });
            if (saved) await RefreshCatalogAfterMutationAsync();
        });
    }

    private void ChangeEditor()
    {
        _editorGeneration++;
        EditorInputsEnabled = true;
    }

    public void OpenNewListEditor()
    {
        ChangeEditor();
        _editorListId = 0;
        EditorListName = $"New List {ActiveListCount + 1}";
        EditorListNotes = "Grouped checklist";
        EditorListColorHex = DefaultListColorHex;
        EditorMode = "List";
        IsEditorOpen = true;
        NotifyEditorCommandStates();
    }

    public void OpenCurrentListEditor()
    {
        if (CurrentList == null)
        {
            return;
        }

        ChangeEditor();
        _editorListId = CurrentList.Id;
        EditorListName = CurrentList.Name;
        EditorListNotes = CurrentList.Notes;
        EditorListColorHex = NormalizeColorHex(CurrentList.ColorHex);
        EditorMode = "List";
        IsEditorOpen = true;
        NotifyEditorCommandStates();
    }

    private bool CanEditVisibleCard(TaskListItemDto? item)
    {
        if (_catalogDisposed || item is null || item.ListId != CurrentList?.Id || !_visibleItems.Contains(item)) return false;
        // A filter change can supersede the read started by Save and outlive IsBusy.
        if (IsBusy) return SavedItemForReopen(item) != null;
        return UsesItemPaging ? ItemPages.Items.Contains(item) : _localItemRead.IsCompletedSuccessfully;
    }

    // The old card stays on screen until the refresh finishes. Only the confirmed
    // row from this selection and editor can safely seed another edit meanwhile.
    private TaskListItemDto? SavedItemForReopen(TaskListItemDto item) =>
        _savedItemDuringRefresh is { } saved && ReferenceEquals(item, _editorItem)
            && saved.Item.Id == item.Id && saved.Item.ListId == item.ListId
            && IsInteractionCurrent(saved.Context) ? saved.Item : null;

    public void OpenItemEditor(TaskListItemDto? item)
    {
        if (IsBusy && item != null) item = SavedItemForReopen(item);
        if (item is null || _catalogDisposed) return;

        ChangeEditor();
        _editorItem = item;
        EditorItemTitle = item.Title;
        EditorItemNotes = item.Notes;
        EditorItemTags = item.Tags;
        RefreshEditorItemTagColors();
        EditorItemDueAt = item.DueAt;
        EditorItemRecurrenceKind = string.IsNullOrWhiteSpace(item.RecurrenceKind) ? "None" : item.RecurrenceKind;
        EditorItemRecurrenceInterval = Math.Max(1, item.RecurrenceInterval);
        EditorItemIsCompleted = item.IsCompleted;
        EditorMode = "Item";
        IsEditorOpen = true;
        NotifyEditorCommandStates();
    }

    public void OpenNewItemEditor()
    {
        if (CurrentList == null)
        {
            return;
        }

        ChangeEditor();
        _editorItem = new TaskListItemDto
        {
            ListId = CurrentList.Id,
            RecurrenceKind = "None",
            RecurrenceInterval = 1
        };
        EditorItemTitle = string.Empty;
        EditorItemNotes = string.Empty;
        _editorItemTagColors.Clear();
        EditorItemTags = string.Empty;
        EditorItemDueAt = null;
        EditorItemRecurrenceKind = "None";
        EditorItemRecurrenceInterval = 1;
        EditorItemIsCompleted = false;
        EditorMode = "Item";
        IsEditorOpen = true;
        NotifyEditorCommandStates();
    }

    public void CloseEditor()
    {
        ChangeEditor();
        IsEditorOpen = false;
        EditorMode = "None";
        _editorItem = null;
    }

    public void ApplyEditorItemTags(IEnumerable<string> tagNames)
    {
        EditorItemTags = string.Join(
            ", ",
            tagNames
                .Select(name => name.Trim())
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase));
    }

    public void ApplyEditorItemTags(IEnumerable<TaskTagDto> tags)
    {
        _editorItemTagColors.Clear();
        foreach (var tag in tags)
        {
            _editorItemTagColors[tag.Name] = tag.ColorHex;
        }

        ApplyEditorItemTags(tags.Select(tag => tag.Name));
    }

    private void PublishSavedList(TaskListDto saved, bool select, string status)
    {
        var existing = Lists.FirstOrDefault(list => list.Id == saved.Id);
        if (existing is null) Lists.Add(saved);
        else Lists[Lists.IndexOf(existing)] = saved;
        if (!select) return;
        CurrentList = saved;
        StatusText = status;
    }

    public async Task SaveCurrentListAsync()
    {
        if (CurrentList == null)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var draft = new TaskListDto
            {
                Id = CurrentList.Id,
                Name = SelectedListName.Trim(),
                Notes = SelectedListNotes.Trim(),
                ColorHex = NormalizeColorHex(SelectedListColorHex),
                IconKey = string.IsNullOrWhiteSpace(CurrentList.IconKey) ? "List" : CurrentList.IconKey,
                SortOrder = CurrentList.SortOrder
            };
            var saved = await SaveOwnedListAsync(draft, (result, select) =>
            {
                if (result.Success) PublishSavedList(result.Entity, select, "List saved.");
                else StatusText = result.ErrorMessage ?? "Unable to save list.";
            });
            if (saved) await RefreshCatalogAfterMutationAsync();
        });
    }

    public async Task SaveEditorAsync()
    {
        if (IsBusy || !IsEditorOpen || !EditorInputsEnabled || !IsEditorOwnershipCurrent()) return;
        var editor = _editorGeneration;
        EditorInputsEnabled = false;
        try
        {
            if (IsListEditor) await SaveEditorListAsync();
            else if (IsItemEditor) await SaveEditorItemAsync();
        }
        finally
        {
            if (_editorGeneration == editor) EditorInputsEnabled = true;
        }
    }

    public async Task ArchiveCurrentListAsync()
    {
        if (CurrentList == null)
        {
            return;
        }

        await RunBusyAsync(async () =>
        {
            var list = CurrentList;
            var outcome = await MutateOwnedItemAsync(async (writer, owner) =>
            {
                await writer.ArchiveListAsync(owner.WorkspaceId, list.Id, owner.Account, _catalogLifetime.Token);
                return new() { Success = true };
            }, local => local.ArchiveList(list.Id), () =>
            {
                Lists.Remove(list);
                CurrentList = Lists.FirstOrDefault();
                StatusText = "List archived.";
                if (IsListEditor && _editorListId == list.Id) CloseEditor();
            }, "Unable to archive list.");
            if (outcome == ListMutationOutcome.Applied) await RefreshCatalogAfterMutationAsync();
        });
    }

    public async Task AddItemAsync()
    {
        if (CurrentList == null || string.IsNullOrWhiteSpace(NewItemTitle))
        {
            return;
        }

        _pendingPlanLimit = null;
        await RunBusyAsync(async () =>
        {
            var titleVersion = _newItemTitleVersion;
            var draft = new TaskListItemDto
            {
                ListId = CurrentList.Id,
                Title = NewItemTitle.Trim(),
                RecurrenceKind = "None",
                RecurrenceInterval = 1
            };
            var outcome = await SaveOwnedItemAsync(draft, _ =>
            {
                if (_newItemTitleVersion == titleVersion) NewItemTitle = string.Empty;
                if (CurrentList?.Id == draft.ListId) StatusText = "Item added.";
            });
            if (outcome == ListMutationOutcome.Applied && CurrentList?.Id == draft.ListId) await RefreshItemsAsync();
        });
    }

    private bool BlockCardChangeDuringEdit(TaskListItemDto item, bool affectsOrder = false)
    {
        if (!IsEditorOpen || !IsItemEditor || _editorItem is not { Id: > 0 } || _editorItem.ListId != item.ListId
            || (!affectsOrder && _editorItem.Id != item.Id)
            || !IsEditorOwnershipCurrent()) return false;
        StatusText = "Save or close the editor before changing this item from its card.";
        return true;
    }

    public async Task ToggleItemAsync(TaskListItemDto item, bool isCompleted)
    {
        if (CurrentList == null || item.ListId != CurrentList.Id || item.IsCompleted == isCompleted || BlockCardChangeDuringEdit(item))
        {
            return;
        }

        var listId = CurrentList.Id;
        await RunBusyAsync(async () =>
        {
            _pendingPlanLimit = null;
            var outcome = await MutateOwnedItemAsync(async (writer, owner) =>
            {
                await writer.ToggleItemAsync(owner.WorkspaceId, listId, item.Id, isCompleted,
                    owner.Account, _catalogLifetime.Token);
                return new() { Success = true };
            }, local => local.ToggleItem(listId, item.Id, isCompleted), () => { }, "Unable to update item.");
            if (outcome == ListMutationOutcome.Applied) await RefreshItemsAsync();
        });
    }

    public async Task<ListMutationOutcome> SaveItemAsync(TaskListItemDto item)
    {
        if (CurrentList == null || item.ListId != CurrentList.Id) return ListMutationOutcome.Rejected;
        _pendingPlanLimit = null;
        var outcome = ListMutationOutcome.Rejected;
        await RunBusyAsync(async () =>
        {
            try
            {
                outcome = await SaveOwnedItemAsync(item, saved =>
                {
                    if (CurrentList?.Id != item.ListId) return;
                    if (item.Id > 0 && saved?.Id == item.Id && saved.ListId == item.ListId)
                        _savedItemDuringRefresh = new(saved, CaptureInteractionContext());
                    StatusText = "Item saved.";
                });
                if (outcome == ListMutationOutcome.Applied && CurrentList?.Id == item.ListId) await RefreshItemsAsync();
            }
            finally { _savedItemDuringRefresh = null; }
        });
        return outcome;
    }

    public Task<ListMutationOutcome> ArchiveItemAsync(TaskListItemDto item) =>
        BlockCardChangeDuringEdit(item) ? Task.FromResult(ListMutationOutcome.Rejected) : ArchiveItemCoreAsync(item);

    private async Task<ListMutationOutcome> ArchiveItemCoreAsync(TaskListItemDto item)
    {
        if (CurrentList == null || item.ListId != CurrentList.Id) return ListMutationOutcome.Rejected;
        var outcome = ListMutationOutcome.Rejected;
        await RunBusyAsync(async () =>
        {
            outcome = await MutateOwnedItemAsync(async (writer, owner) =>
            {
                await writer.ArchiveItemAsync(owner.WorkspaceId, owner.ListId, item.Id, owner.Account, _catalogLifetime.Token);
                return new() { Success = true };
            }, local => local.ArchiveItem(item.ListId, item.Id), () => StatusText = "Item archived.", "Unable to archive item.");
            if (outcome == ListMutationOutcome.Applied) await RefreshItemsAsync();
        });
        return outcome;
    }

    public Task MoveItemAsync(TaskListItemDto item, int direction)
    {
        // Reordering a neighbor can change the sort order stored in the open draft too.
        if (BlockCardChangeDuringEdit(item, affectsOrder: true)) return Task.CompletedTask;
        return RunBusyAsync(() => MoveItemCoreAsync(item, direction));
    }

    private async Task MoveItemCoreAsync(TaskListItemDto item, int direction)
    {
        if (HasUncertainMutation || CurrentList == null || item.ListId != CurrentList.Id || direction is not (-1 or 1)) return;
        if (UsesItemPaging)
        {
            await MoveOwnedItemAsync(item, direction);
            return;
        }
        var listId = CurrentList.Id;
        var localScope = CaptureLocalListServices();
        var items = localScope.GetItems(listId, new TaskListItemSearchOptions { IncludeCompleted = true })
            .Where(listItem => listItem.ArchivedAt == null)
            .OrderBy(listItem => listItem.SortOrder)
            .ThenBy(listItem => listItem.Id)
            .ToList();
        var index = items.FindIndex(listItem => listItem.Id == item.Id);
        var target = index + direction;
        if (index < 0 || target < 0 || target >= items.Count)
        {
            return;
        }

        (items[index], items[target]) = (items[target], items[index]);
        var outcome = await MutateOwnedItemAsync(
            (_, _) => throw new InvalidOperationException("A local move cannot change data mode."),
            _ => localScope.ReorderItems(listId, items.Select(listItem => listItem.Id).ToList()),
            () => StatusText = "Item moved.", "Could not move the item.");
        if (outcome == ListMutationOutcome.Applied) await RefreshItemsAsync();
    }

    public async Task ConvertItemToTaskAsync(TaskListItemDto item) =>
        await TryCopyItemToTaskAsync(item);

    private async Task<bool> TryCopyItemToTaskAsync(TaskListItemDto item)
    {
        if (_catalogDisposed || IsBusy || HasUncertainMutation || CurrentList == null || item.Id <= 0 || item.ListId != CurrentList.Id)
        {
            return false;
        }

        if (UsesItemPaging) return await CopyOwnedItemToTaskAsync(item);

        var listId = CurrentList.Id;
        var itemId = item.Id;
        var interaction = CaptureInteractionContext();
        var localScope = CaptureLocalListServices();
        var localBoards = LocalTaskScope.CaptureBoards(_boardServices, interaction.WorkspaceId);
        var copied = false;
        await RunBusyAsync(async () =>
        {
            TakePendingPlanLimit();
            LoadErrorMessage = string.Empty;
            try
            {
                var destination = await GetCopyDestinationAsync(interaction, localBoards);
                if (destination == null || !IsInteractionCurrent(interaction)) return;

                // Only the destination reads are cancellable. Let an initiated write finish.
                var result = await Task.Run(() => localScope.ConvertItemToTask(
                    listId, itemId, destination.Value.BoardId, destination.Value.ColumnName));
                if (!IsInteractionCurrent(interaction)) return;
                if (!result.Success)
                {
                    ApplyMutationFailure(result, "Unable to copy item to a board task.");
                    return;
                }

                StatusText = "Item copied to board task.";
                copied = true;
            }
            catch (CloudSessionRefreshUnavailableException ex)
            {
                if (IsInteractionCurrent(interaction)) ApplyExpectedCloudLoadError(ex.Message);
            }
        });
        return copied;
    }

    private async Task<(int BoardId, string? ColumnName)?> GetCopyDestinationAsync(
        ListInteractionContext interaction, IBoardServices localBoards)
    {
        if (!IsInteractionCurrent(interaction)) return null;
        var cancellationToken = _catalogLifetime.Token;
        // The shared local/cloud service contract is synchronous. Never start its
        // HTTP awaits on the dispatcher and then block that same dispatcher.
        try
        {
            var board = await Task.Run(() => localBoards.GetBoards().FirstOrDefault(), cancellationToken);
            if (!IsInteractionCurrent(interaction)) return null;
            if (board == null)
            {
                StatusText = "Create a board before copying a list item to a task.";
                return null;
            }

            var column = await Task.Run(() => localBoards.GetColumns(board.Id).FirstOrDefault()?.ColumnName, cancellationToken);
            return IsInteractionCurrent(interaction) ? (board.Id, column) : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task ArchiveEditorAsync()
    {
        if (!IsEditorOwnershipCurrent()) return;
        if (IsListEditor && _editorListId > 0)
        {
            var list = Lists.FirstOrDefault(item => item.Id == _editorListId);
            if (list != null)
            {
                CurrentList = list;
                await ArchiveCurrentListAsync();
            }

            return;
        }

        if (IsItemEditor && _editorItem?.Id > 0)
        {
            var editorItem = _editorItem;
            if (await ArchiveItemCoreAsync(editorItem) == ListMutationOutcome.Applied && ReferenceEquals(editorItem, _editorItem))
                CloseEditor();
        }
    }

    public async Task ConvertEditorItemAsync()
    {
        if (!IsEditorOwnershipCurrent()) return;
        if (IsItemEditor && _editorItem?.Id > 0)
        {
            var editorItem = _editorItem;
            if (await TryCopyItemToTaskAsync(editorItem) && ReferenceEquals(_editorItem, editorItem))
            {
                CloseEditor();
            }
        }
    }

    public async Task<TaskListItemDto?> SelectListItemAsync(int listId, int itemId) =>
        (await SelectListItemForOpenAsync(listId, itemId))?.Item;

    // A tag change or refresh can replace the page read that a link was waiting for.
    // Wait for the current read without starting another one or following a different selection.
    private async Task<bool> LinkedItemPageReadyAsync(ListInteractionContext interaction, ListItemQueryOwner? query)
    {
        bool Current() => IsInteractionCurrent(interaction) && query == CaptureItemQuery();
        if (query is null)
        {
            while (Current() && !_localItemRead.IsCompleted) await _localItemRead;
            return Current() && _localItemRead.IsCompletedSuccessfully && !HasLoadError;
        }
        while (Current() && ItemPages.IsLoading)
        {
            var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnStateChanged(object? sender, EventArgs args)
            {
                if (!ItemPages.IsLoading) idle.TrySetResult();
            }
            ItemPages.StateChanged += OnStateChanged;
            try
            {
                if (ItemPages.IsLoading) await idle.Task;
            }
            finally
            {
                ItemPages.StateChanged -= OnStateChanged;
            }
        }
        // Clearing a page also makes it idle. Only a successful read publishes a version.
        return Current() && ItemPages.CollectionVersion is not null && !ItemPages.IsAccessDenied && !ItemPages.HasError;
    }

    public async Task<ListItemSelection?> SelectListItemForOpenAsync(int listId, int itemId)
    {
        if (_catalogDisposed) return null;
        var initiatingOwner = CurrentEditorOwnership();
        bool CurrentOwner() => !_catalogDisposed && initiatingOwner == CurrentEditorOwnership();
        if (UsesCatalogPaging)
        {
            var filters = (SearchQuery.Trim(), ShowCompleted);
            if (!await SelectCatalogListAsync(listId) || filters != (SearchQuery.Trim(), ShowCompleted)) return null;
            if (!await LinkedItemPageReadyAsync(CaptureInteractionContext(), CaptureItemQuery())) return null;
        }
        if (!CurrentOwner()) return null;
        if (Lists.Count == 0)
        {
            await RefreshAsync();
        }
        if (!CurrentOwner()) return null;

        var list = Lists.FirstOrDefault(item => item.Id == listId);
        if (list == null)
        {
            StatusText = "That list item could not be found.";
            return null;
        }

        CurrentList = list;
        var interaction = CaptureInteractionContext();
        var queryOwner = CaptureItemQuery();
        var itemFilters = (SearchQuery.Trim(), ShowCompleted);
        var wasVisible = FindLinkedRow(listId, itemId, queryOwner) is not null;
        var local = queryOwner is null ? CaptureLocalListServices() : null;
        async Task<ExpectedCloudReadResult<TaskListItemDto?>> ReadDetailAsync()
        {
            try
            {
                return queryOwner is not null
                    ? new ExpectedCloudReadResult<TaskListItemDto?>(
                        await (_itemPageReader as IClientListDetailReader ?? throw new InvalidOperationException("The owned item reader is unavailable."))
                            .ReadItemAsync(queryOwner.WorkspaceId, list.Id, itemId, queryOwner.Account, _catalogLifetime.Token), null)
                    : await RunExpectedCloudReadAsync(() =>
                    {
                        if (!CurrentOwner()) throw new OperationCanceledException();
                        return local!.GetItem(list.Id, itemId);
                    });
            }
            catch (OperationCanceledException) when (!CurrentOwner())
            {
                return new(null, null);
            }
            catch (Exception ex) when (queryOwner is not null && ex is
                System.Net.Http.HttpRequestException or OperationCanceledException or TimeoutException or
                UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException or
                System.IO.IOException or CloudSessionRefreshUnavailableException or
                KanbanApiUnavailableException or CloudEnvironmentAccessDeniedException or
                CloudWorkspaceSignInRequiredException or CloudWorkspaceAccessRequiredException)
            {
                // A link can outlive the item or its permissions. Don't publish a late error to another editor.
                return new(null, "Could not open this list item. Refresh the list and try again.");
            }
        }

        var itemResult = await ReadDetailAsync();
        if (!IsInteractionCurrent(interaction) || !CurrentOwner() || itemFilters != (SearchQuery.Trim(), ShowCompleted)
            || (queryOwner is not null && queryOwner != CaptureItemQuery())) return null;
        if (queryOwner is not null && itemResult.ErrorMessage is { } error)
        {
            // The refreshable banner owns the error. Keep it out of the persistent list header.
            LoadErrorMessage = error;
            return null;
        }
        if (ApplyExpectedCloudLoadError(itemResult.ErrorMessage))
        {
            return null;
        }

        var target = itemResult.Value;
        if (target == null || target.Id != itemId || target.ListId != listId || target.ArchivedAt is not null)
        {
            StatusText = "That list item could not be found.";
            return null;
        }

        // Await the refresh even when revealing completed items. The property setter starts it in the background.
        if (target.IsCompleted) SetProperty(ref _showCompleted, true, nameof(ShowCompleted));
        var refreshedQuery = CaptureItemQuery();
        var refreshedFilters = (SearchQuery.Trim(), ShowCompleted);
        await RefreshItemsAsync();
        if (!await LinkedItemPageReadyAsync(interaction, refreshedQuery) || CurrentList?.Id != listId ||
            refreshedFilters != (SearchQuery.Trim(), ShowCompleted)) return null;

        // A refresh can observe an edit made after the detail request. Opening stale fields
        // would overwrite that edit on save. Off-page links still need the owned detail.
        var row = FindLinkedRow(listId, itemId, refreshedQuery);
        if (row?.ArchivedAt is not null || (row is null && wasVisible && (refreshedQuery is null || ItemPages.IsComplete)))
        {
            LoadErrorMessage = "This item changed. Refresh the list and try again.";
            return null;
        }
        if (row is null)
        {
            // A filtered or paged list may never have shown the linked item.
            // Confirm it still exists before a stale save could undo an archive.
            var version = _refreshItemsVersion;
            var pageVersion = ItemPages.CollectionVersion;
            var confirmed = await ReadDetailAsync();
            if (!IsInteractionCurrent(interaction) || version != _refreshItemsVersion ||
                refreshedFilters != (SearchQuery.Trim(), ShowCompleted) || refreshedQuery != CaptureItemQuery() ||
                (refreshedQuery is not null && (ItemPages.IsLoading || ItemPages.HasError || ItemPages.IsAccessDenied ||
                                               pageVersion != ItemPages.CollectionVersion))) return null;
            if (confirmed.ErrorMessage is { } message)
            {
                LoadErrorMessage = message;
                return null;
            }
            if (confirmed.Value is not { ArchivedAt: null } current || current.Id != itemId || current.ListId != listId)
            {
                LoadErrorMessage = "This item changed. Refresh the list and try again.";
                return null;
            }
            return new(current, interaction);
        }
        if (target.UpdatedAt is null || row.UpdatedAt >= target.UpdatedAt)
            target = row;
        return new(target, interaction);
    }

    private TaskListItemDto? FindLinkedRow(int listId, int itemId, ListItemQueryOwner? query)
    {
        IEnumerable<TaskListItemDto> rows = query is null ? _visibleItems : ItemPages.Items;
        return rows.FirstOrDefault(row => row.ListId == listId && row.Id == itemId);
    }

    public async Task RefreshTagCatalogAsync()
    {
        await RefreshTagCatalogCoreAsync();
        if (!_catalogDisposed) await RefreshItemsAsync();
    }

    private Task RefreshItemsAsync()
    {
        if (_catalogDisposed) return Task.CompletedTask;
        if (UsesItemPaging) return ResetAndLoadItemsAsync();
        _localItemRead = RefreshLocalItemsAsync();
        return _localItemRead;
    }

    private async Task RefreshLocalItemsAsync()
    {
        ItemPages.Clear();
        var refreshVersion = Interlocked.Increment(ref _refreshItemsVersion);
        if (CurrentList == null)
        {
            _visibleItems.Clear();
            ItemGroups.Clear();
            VisibleItemCount = 0;
            return;
        }

        IReadOnlyList<TaskListItemDto> items;
        var listId = CurrentList.Id;
        var workspaceId = CurrentWorkspaceId;
        var localItems = CaptureLocalListServices();
        var filters = new TaskListItemSearchOptions { Query = SearchQuery, IncludeCompleted = ShowCompleted };
        bool CurrentItems() => !_catalogDisposed && refreshVersion == _refreshItemsVersion && !UsesItemPaging &&
            CurrentWorkspaceId == workspaceId && CurrentList?.Id == listId;
        try
        {
            var result = await RunExpectedCloudReadAsync(() =>
            {
                if (!CurrentItems()) throw new OperationCanceledException();
                return localItems.GetItems(listId, filters);
            });
            if (!CurrentItems()) return;
            if (ApplyExpectedCloudLoadError(result.ErrorMessage))
            {
                _visibleItems.Clear();
                ItemGroups.Clear();
                VisibleItemCount = 0;
                return;
            }

            items = result.Value ?? [];
            LoadErrorMessage = string.Empty;
        }
        catch (OperationCanceledException) when (!CurrentItems())
        {
            return;
        }
        catch (Exception ex) when (TryApplyExpectedCloudLoadError(ex))
        {
            _visibleItems.Clear();
            ItemGroups.Clear();
            VisibleItemCount = 0;
            return;
        }

        if (!CurrentItems())
        {
            return;
        }

        _visibleItems.Clear();
        _visibleItems.AddRange(items);
        RebuildItemGroups();
    }

    private async Task RefreshTagCatalogCoreAsync()
    {
        if (_catalogDisposed) return;
        var workspaceId = CurrentWorkspaceId;
        var refreshVersion = Interlocked.Increment(ref _refreshTagCatalogVersion);
        var tagAccount = _pageSession is null ? null : new ClientBillingAccountContext(
            _pageSession.GetRememberedUser()?.Id, _pageSession.AuthenticationGeneration);
        bool Current() => !_catalogDisposed && refreshVersion == _refreshTagCatalogVersion && CurrentWorkspaceId == workspaceId
            && (tagAccount is null || _pageSession!.GetRememberedUser()?.Id == tagAccount.AccountId
                && _pageSession.AuthenticationGeneration == tagAccount.AuthenticationGeneration);
        if (workspaceId is not > 0)
        {
            _tagCatalogWorkspaceId = null;
            _tagColors.Clear();
            return;
        }

        if (_tagCatalogWorkspaceId != workspaceId)
        {
            _tagCatalogWorkspaceId = workspaceId;
            _tagColors.Clear();
        }

        var editorDisplay = _visibleItems.FirstOrDefault(item => item.Id == _editorItem?.Id)?.TagDisplay
            ?? _editorItem?.TagDisplay;
        if (UsesItemPaging && _visibleItems.All(item => item.TagDisplay is not null)
            && (!IsEditorOpen || !IsItemEditor || SplitTags(EditorItemTags)
                .All(name => editorDisplay?.Any(entry => entry.RawName == name) == true)))
        {
            _tagColors.Clear();
            // A retained editor snapshot must not overwrite a refreshed page's colors.
            foreach (var entry in (editorDisplay ?? [])
                .Concat(_visibleItems.SelectMany(item => item.TagDisplay!)))
            {
                _tagColors[entry.RawName] = entry.ColorHex ?? ListItemCard.FallbackTagColorHex;
            }

            RefreshEditorItemTagColors();
            return;
        }

        KanbanTasker.Presentation.Services.IClientTagCatalogSession? tagSession = null;
        try
        {
            var cancellationToken = _catalogLifetime.Token;
            if (_workspaceTagCatalogService is KanbanTasker.Presentation.Services.IClientTagCatalogSessionFactory factory)
            {
                tagSession = await factory.OpenTagSessionAsync(workspaceId.Value, cancellationToken);
                if (!Current()) return;
            }
            var tags = tagSession is null
                ? await _workspaceTagCatalogService.GetTagsAsync(workspaceId.Value, cancellationToken)
                : await KanbanTasker.Presentation.Paging.SelectedTagBatchReader.ReadAsync(
                    _visibleItems.SelectMany(item => SplitTags(item.Tags)).Concat(SplitTags(EditorItemTags)),
                    workspaceId.Value, tagSession.ReadSelectionAsync, cancellationToken);
            if (!Current())
            {
                return;
            }
            if (tagSession is not null && !tagSession.IsCurrent) return;

            _tagColors.Clear();
            foreach (var tag in tags)
            {
                if (!string.IsNullOrWhiteSpace(tag.Name))
                {
                    _tagColors[tag.Name.Trim()] = string.IsNullOrWhiteSpace(tag.ColorHex)
                        ? ListItemCard.FallbackTagColorHex
                        : tag.ColorHex;
                }
            }

            RefreshEditorItemTagColors();
        }
        catch (Exception exception)
        {
            // Tag colors are optional presentation metadata. Preserve the last
            // successful catalog and keep list items usable during an outage.
            if (Current()
                && (tagSession is not null && !tagSession.IsCurrent || exception is KanbanTasker.Api.Client.KanbanApiException
                    { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
                        or System.Net.HttpStatusCode.PaymentRequired or System.Net.HttpStatusCode.NotFound }))
            {
                _tagColors.Clear();
                RefreshEditorItemTagColors();
            }
        }
        finally { tagSession?.Dispose(); }

    }

    private void RefreshEditorItemTagColors()
    {
        _editorItemTagColors.Clear();
        foreach (var name in SplitTags(EditorItemTags))
        {
            if (_tagColors.TryGetValue(name, out var colorHex))
            {
                _editorItemTagColors[name] = colorHex;
            }
        }

        OnPropertyChanged(nameof(EditorItemTagChips));
    }

    private void RebuildItemGroups()
    {
        var groups = GroupByDueDate
            ? _visibleItems
                .GroupBy(GetDueGroup)
                .OrderBy(group => GetDueGroupRank(group.Key))
                .Select(group => new ListItemGroup(
                    group.Key,
                    group.OrderBy(item => item.SortOrder)
                        .Select(item => new ListItemCard(item, _tagColors, group.Key))))
            : [new ListItemGroup(
                "Manual order",
                _visibleItems.OrderBy(item => item.SortOrder)
                    .Select(item => new ListItemCard(item, _tagColors, "Manual order")))];

        VisibleItemCount = _visibleItems.Count;
        if (UsesItemPaging)
        {
            ReconcilePagedItemGroups(groups.ToList());
            return;
        }
        ItemGroups.Clear();
        foreach (var group in groups)
        {
            ItemGroups.Add(group);
        }
    }

    private async Task SaveEditorListAsync()
    {
        if (string.IsNullOrWhiteSpace(EditorListName))
        {
            return;
        }

        _pendingPlanLimit = null;
        await RunBusyAsync(async () =>
        {
            var existing = Lists.FirstOrDefault(item => item.Id == _editorListId);
            var draft = new TaskListDto
            {
                Id = _editorListId,
                Name = EditorListName.Trim(),
                Notes = EditorListNotes.Trim(),
                ColorHex = NormalizeColorHex(EditorListColorHex),
                IconKey = string.IsNullOrWhiteSpace(existing?.IconKey) ? "List" : existing.IconKey,
                SortOrder = existing?.SortOrder ?? ActiveListCount
            };

            var saved = await SaveOwnedListAsync(draft, (result, select) =>
            {
                if (result.Success)
                {
                    PublishSavedList(result.Entity, select, _editorListId == 0 ? "List created." : "List saved.");
                    CloseEditor();
                }
                else ApplyMutationFailure(result, "Unable to save list.");
            });
            if (saved) await RefreshCatalogAfterMutationAsync();
        });
    }

    private async Task SaveEditorItemAsync()
    {
        if (CurrentList == null || _editorItem == null || _editorItem.ListId != CurrentList.Id || string.IsNullOrWhiteSpace(EditorItemTitle))
        {
            return;
        }

        if (_editorDueTimeChanged && EditorItemDueDate is { } dueDate && !TaskDatePresentation.TryResolveLocalTime(
            dueDate.Date.Add(EditorItemDueTime), _editorTimeZone, out _, out var timeError))
        {
            StatusText = timeError;
            return;
        }

        var item = new TaskListItemDto
        {
            Id = _editorItem.Id,
            ListId = CurrentList.Id,
            Title = EditorItemTitle.Trim(),
            Notes = EditorItemNotes.Trim(),
            Tags = EditorItemTags,
            IsCompleted = EditorItemIsCompleted,
            SortOrder = _editorItem.SortOrder,
            DueAt = EditorItemDueAt,
            CompletedAt = EditorItemIsCompleted ? _editorItem.CompletedAt ?? DateTimeOffset.Now : null,
            CreatedAt = _editorItem.CreatedAt,
            UpdatedAt = _editorItem.UpdatedAt,
            ArchivedAt = _editorItem.ArchivedAt,
            RecurrenceKind = string.IsNullOrWhiteSpace(EditorItemRecurrenceKind) ? "None" : EditorItemRecurrenceKind,
            RecurrenceInterval = Math.Max(1, (int)Math.Round(EditorItemRecurrenceInterval)),
            RecurrenceSourceItemId = _editorItem.RecurrenceSourceItemId
        };

        var editorItem = _editorItem;
        var editorGeneration = _editorGeneration;
        var outcome = await SaveItemAsync(item);
        if (outcome == ListMutationOutcome.Applied && editorGeneration == _editorGeneration
            && ReferenceEquals(editorItem, _editorItem))
        {
            CloseEditor();
        }
    }

    private DateTimeOffset? CombineEditorItemDueAt()
    {
        if (!_editorDueTimeChanged) return _originalEditorDueAt;
        if (EditorItemDueDate is not { } date)
        {
            return null;
        }

        var localDateTime = date.Date.Add(EditorItemDueTime);
        return TaskDatePresentation.TryResolveLocalTime(localDateTime, _editorTimeZone, out var resolved, out _)
            ? resolved : null;
    }

    private void SetEditorItemDueAt(DateTimeOffset? dueAt)
    {
        _originalEditorDueAt = dueAt;
        _editorDueTimeChanged = false;
        var localDue = TaskDatePresentation.LocalInstant(dueAt, _editorTimeZone);
        var dueDate = TaskDatePresentation.PickerDate(localDue, _editorTimeZone);
        var dueTime = localDue is { } value
            ? new TimeSpan(value.Hour, value.Minute, 0)
            : DefaultItemDueTime;

        var dateChanged = _editorItemDueDate != dueDate;
        var timeChanged = _editorItemDueTime != dueTime;
        _editorItemDueDate = dueDate;
        _editorItemDueTime = dueTime;

        if (dateChanged)
        {
            OnPropertyChanged(nameof(EditorItemDueDate));
            OnPropertyChanged(nameof(HasEditorItemDueDate));
        }

        if (timeChanged)
        {
            OnPropertyChanged(nameof(EditorItemDueTime));
        }

        if (dateChanged || timeChanged)
        {
            OnPropertyChanged(nameof(EditorItemDueAt));
        }
    }

    private static IReadOnlyList<string> SplitTags(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

    private void ApplyMutationFailure(RowOpResult result, string fallbackMessage)
    {
        StatusText = result.ErrorMessage ?? fallbackMessage;
        var title = result.ErrorCode switch
        {
            "max_lists" => "List limit reached",
            "max_list_items" => "List item limit reached",
            "max_tasks" => "Task limit reached",
            _ => null
        };
        if (title == null)
        {
            return;
        }

        _pendingPlanLimit = new PlanLimitRequest(result.ErrorCode!, title, StatusText);
        OnPropertyChanged(nameof(HasPendingPlanLimit));
    }

    private bool CanSaveCurrentList() => CurrentList != null && !IsBusy && !HasUncertainMutation && !string.IsNullOrWhiteSpace(SelectedListName);

    private bool CanAddItem() => CurrentList != null && !IsBusy && !HasUncertainMutation && !string.IsNullOrWhiteSpace(NewItemTitle);

    private bool CanSaveEditor() => !IsBusy && !HasUncertainMutation &&
        ((IsListEditor && !string.IsNullOrWhiteSpace(EditorListName)) ||
         (IsItemEditor && CurrentList != null && !string.IsNullOrWhiteSpace(EditorItemTitle)));

    private bool CanArchiveEditor() => !IsBusy && !HasUncertainMutation &&
        ((IsListEditor && _editorListId > 0) ||
         (IsItemEditor && _editorItem?.Id > 0));

    private bool CanConvertEditorItem() => !IsBusy && !HasUncertainMutation && IsItemEditor && _editorItem?.Id > 0;

    private void LoadSelectedListDraft()
    {
        SelectedListName = CurrentList?.Name ?? string.Empty;
        SelectedListNotes = CurrentList?.Notes ?? string.Empty;
        SelectedListColorHex = NormalizeColorHex(CurrentList?.ColorHex);
        StatusText = CurrentList == null ? "Create a list to start adding checklist items." : "Ready to add checklist items.";
    }

    private void NotifyCommandStates()
    {
        (AcknowledgeMutationCommand as IRelayCommand)?.NotifyCanExecuteChanged();
        ((CommunityToolkit.Mvvm.Input.RelayCommand)CreateListCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)SaveCurrentListCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)ArchiveCurrentListCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)AddItemCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)RefreshCommand).NotifyCanExecuteChanged();
        ((CommunityToolkit.Mvvm.Input.RelayCommand)OpenListEditorCommand).NotifyCanExecuteChanged();
        ((IRelayCommand)OpenNewItemEditorCommand).NotifyCanExecuteChanged();
        ((IRelayCommand)OpenItemEditorCommand).NotifyCanExecuteChanged();
        ((IRelayCommand)CloseEditorCommand).NotifyCanExecuteChanged();
        NotifyEditorCommandStates();
    }

    private void NotifyEditorCommandStates()
    {
        ((AsyncRelayCommand)SaveEditorCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)ArchiveEditorCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)ConvertEditorItemCommand).NotifyCanExecuteChanged();
    }

    private bool _busyReading;

    private async Task RunBusyAsync(Func<Task> action, bool isReadOnly = false)
    {
        if (IsBusy)
        {
            return;
        }

        try
        {
            _busyReading = isReadOnly;
            IsBusy = true;
            await action();
        }
        catch (Exception ex) when (TryApplyExpectedCloudLoadError(ex))
        {
            Lists.Clear();
            ItemGroups.Clear();
            CurrentList = null;
            VisibleItemCount = 0;
        }
        finally
        {
            _busyReading = false;
            IsBusy = false;
        }
    }

    private bool TryApplyExpectedCloudLoadError(Exception ex)
    {
        if (ex is CloudWorkspaceSignInRequiredException or
            CloudWorkspaceAccessRequiredException or
            CloudSessionRefreshUnavailableException)
        {
            return ApplyExpectedCloudLoadError(ex.Message);
        }

        return false;
    }

    private bool ApplyExpectedCloudLoadError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        LoadErrorMessage = message;
        StatusText = message;
        return true;
    }

    private static Task<ExpectedCloudReadResult<T>> RunExpectedCloudReadAsync<T>(Func<T> read) =>
        Task.Run(() =>
        {
            try
            {
                return new ExpectedCloudReadResult<T>(read(), null);
            }
            catch (Exception ex) when (ex is CloudWorkspaceSignInRequiredException or
                                       CloudWorkspaceAccessRequiredException or
                                       CloudSessionRefreshUnavailableException)
            {
                return new ExpectedCloudReadResult<T>(default, ex.Message);
            }
        });

    private static string GetDueGroup(TaskListItemDto item)
    {
        if (item.IsCompleted)
        {
            return "Completed";
        }

        if (item.DueAt == null)
        {
            return "No due date";
        }

        var dueDate = item.DueAt.Value.LocalDateTime.Date;
        var today = DateTime.Today;
        if (dueDate < today)
        {
            return "Past due";
        }

        if (dueDate == today)
        {
            return "Today";
        }

        if (dueDate == today.AddDays(1))
        {
            return "Tomorrow";
        }

        return "Upcoming";
    }

    private static int GetDueGroupRank(string groupName) => groupName switch
    {
        "Past due" => 0,
        "Today" => 1,
        "Tomorrow" => 2,
        "Upcoming" => 3,
        "No due date" => 4,
        "Completed" => 5,
        _ => 6
    };

    private static string NormalizeColorHex(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return DefaultListColorHex;
        }

        var hex = trimmed.TrimStart('#');
        if (hex.Length != 6 ||
            !byte.TryParse(hex[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _) ||
            !byte.TryParse(hex.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _) ||
            !byte.TryParse(hex.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
        {
            return DefaultListColorHex;
        }

        return $"#{hex.ToUpperInvariant()}";
    }

    private sealed record ExpectedCloudReadResult<T>(T? Value, string? ErrorMessage);
}
