using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class MicrosoftTodoViewModel : Observable
{
    private static readonly TimeSpan AutoRefreshStaleAfter = TimeSpan.FromMinutes(3);
    private static bool s_autoRefreshAttemptedThisSession;

    private readonly IMicrosoftTodoSyncService _todoSyncService;
    private MicrosoftTodoImportContext? _importContext;
    private readonly Dictionary<MicrosoftTodoTaskCacheDto, MicrosoftTodoImportContext> _taskImportOwners = new();
    private readonly IWorkspaceSelectionService _workspaceSelectionService;
    private readonly ISettingsService _settings;
    private readonly bool _usesServerSignIn;
    private readonly HashSet<string> _completingTaskKeys = new(StringComparer.Ordinal);
    private MicrosoftTodoTaskCacheDto? _selectedTask;
    private string _selectedList = "All";
    private string _query = string.Empty;
    private bool _showCompleted;
    private bool _todayOnly;
    private bool _importantOnly;
    private bool _plannedOnly;
    private bool _isBusy;
    private bool _isRefreshing;
    private bool _isInitialized;
    private string _statusText = "Checking Microsoft To Do...";
    private string _accountText = string.Empty;
    private MicrosoftTodoSyncSummaryDto _syncSummary = new();
    private MicrosoftTodoConnectionPresentationState _connectionState = MicrosoftTodoConnectionPresentationState.Checking;

    public MicrosoftTodoViewModel(
        IMicrosoftTodoSyncService todoSyncService,
        IWorkspaceSelectionService workspaceSelectionService,
        ISettingsService settings,
        IBackendSessionService? backendSessionService = null)
    {
        _usesServerSignIn = backendSessionService?.UsesServerSignIn == true;
        _todoSyncService = todoSyncService;
        _workspaceSelectionService = workspaceSelectionService;
        _settings = settings;
        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(force: true), () => CanRefresh);
        RetryConnectionCommand = new AsyncRelayCommand(RetryConnectionAsync, () => !IsBusy && !IsRefreshing);
        ConnectCommand = new AsyncRelayCommand(ConnectAsync, () => !IsBusy && !IsRefreshing);
        DisconnectCommand = new AsyncRelayCommand(DisconnectAsync, () => !IsBusy && !IsRefreshing && ShowDisconnectButton);
        CopySelectedCommand = new AsyncRelayCommand(CopySelectedAsync, () => CanImport && SelectedTasks.Count > 0);
        ClearSelectionCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(ClearSelection);
        LoadedCommand = new AsyncRelayCommand(InitializeAsync, () => !IsBusy);
        InitializeDestinationPaging();
    }

    public ObservableCollection<MicrosoftTodoTaskCacheDto> Tasks { get; } = [];
    public ObservableCollection<MicrosoftTodoTaskCacheDto> FilteredTasks { get; } = [];
    public ObservableCollection<MicrosoftTodoTaskItemViewModel> FilteredTaskItems { get; } = [];
    public ObservableCollection<MicrosoftTodoTaskCacheDto> SelectedTasks { get; } = [];
    public ObservableCollection<MicrosoftTodoListCacheDto> Lists { get; } = [];
    public ObservableCollection<string> ListOptions { get; } = ["All"];
    public ObservableCollection<WorkspaceDto> Workspaces { get; } = [];
    public ObservableCollection<BoardDto> Boards { get; } = [];
    public ObservableCollection<string> ColumnOptions { get; } = [];
    public ObservableCollection<string> Priorities { get; } = ["None", "Low", "Medium", "High", "Critical"];

    public ICommand RefreshCommand { get; }
    public ICommand RetryConnectionCommand { get; }
    public ICommand ConnectCommand { get; }
    public ICommand DisconnectCommand { get; }
    public ICommand CopySelectedCommand { get; }
    public ICommand ClearSelectionCommand { get; }
    public IAsyncRelayCommand LoadedCommand { get; }

    public MicrosoftTodoTaskCacheDto? SelectedTask
    {
        get => _selectedTask;
        set => SetProperty(ref _selectedTask, value);
    }

    public string SelectedList
    {
        get => _selectedList;
        set
        {
            if (SetProperty(ref _selectedList, value))
            {
                ApplyFilters();
            }
        }
    }

    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value))
            {
                ApplyFilters();
            }
        }
    }

    public bool ShowCompleted
    {
        get => _showCompleted;
        set
        {
            if (SetProperty(ref _showCompleted, value))
            {
                ApplyFilters();
            }
        }
    }

    public bool TodayOnly
    {
        get => _todayOnly;
        set
        {
            if (SetProperty(ref _todayOnly, value))
            {
                ApplyFilters();
            }
        }
    }

    public bool ImportantOnly
    {
        get => _importantOnly;
        set
        {
            if (SetProperty(ref _importantOnly, value))
            {
                ApplyFilters();
            }
        }
    }

    public bool PlannedOnly
    {
        get => _plannedOnly;
        set
        {
            if (SetProperty(ref _plannedOnly, value))
            {
                ApplyFilters();
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                LoadedCommand.NotifyCanExecuteChanged();
                (RefreshCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                (RetryConnectionCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                (ConnectCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                (DisconnectCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                NotifyImportAvailabilityChanged();
                NotifyBulkCommands();
            }
        }
    }

    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set
        {
            if (SetProperty(ref _isRefreshing, value))
            {
                (RefreshCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                (RetryConnectionCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                (ConnectCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                (DisconnectCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                NotifyImportAvailabilityChanged();
            }
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string AccountText
    {
        get => _accountText;
        private set
        {
            if (SetProperty(ref _accountText, value))
            {
                OnPropertyChanged(nameof(ShowConnectButton));
                OnPropertyChanged(nameof(ShowCloudConnectButton));
                OnPropertyChanged(nameof(ShowDisconnectButton));
                OnPropertyChanged(nameof(AccountStatusText));
                (DisconnectCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            }
        }
    }

    public MicrosoftTodoSyncSummaryDto SyncSummary
    {
        get => _syncSummary;
        private set
        {
            if (SetProperty(ref _syncSummary, value))
            {
                OnPropertyChanged(nameof(SyncSummaryText));
                OnPropertyChanged(nameof(LastRefreshText));
                NotifyCachePresentationChanged();
            }
        }
    }

    public MicrosoftTodoConnectionPresentationState ConnectionState
    {
        get => _connectionState;
        private set
        {
            if (!SetProperty(ref _connectionState, value))
            {
                return;
            }

            if (!IsConnected)
            {
                ClearSelection();
            }

            ReconcileFilteredTaskItems();
            NotifyConnectionStateChanged();
        }
    }

    public string SyncSummaryText => IsConnected
        ? $"{SyncSummary.CachedTaskCount} Microsoft To Do task(s) available to import"
        : BuildCachedTasksMessage(includeNextAction: false);

    public string SummaryTitle => IsConnected ? "Import to Kanban" : "Cached Microsoft To Do tasks";

    public string SummaryDescription => IsConnected
        ? "Imported tasks become Kanban tasks and are not kept in sync with Microsoft To Do."
        : "Cached tasks are browse-only until a live Microsoft To Do connection is verified.";

    public string LastRefreshText => SyncSummary.LastRefreshAt == null
        ? "Not refreshed yet"
        : $"Last refresh {SyncSummary.LastRefreshAt.Value.LocalDateTime:g}";

    public bool HasSelectedTasks => SelectedTasks.Count > 0;

    public bool IsConnected => ConnectionState == MicrosoftTodoConnectionPresentationState.Connected;

    public bool HasCachedTasks => SyncSummary.CachedTaskCount > 0;

    public bool CanImport => IsConnected && !IsBusy && !IsRefreshing;

    public bool CanRefresh => IsConnected && !IsBusy && !IsRefreshing;

    public bool ShowImportActions => IsConnected;

    public bool ShowTaskWorkspace =>
        ConnectionState != MicrosoftTodoConnectionPresentationState.KanbanSignInRequired &&
        (IsConnected || HasCachedTasks);

    public bool ShowDisconnectedEmptyState => !ShowTaskWorkspace && ConnectionState != MicrosoftTodoConnectionPresentationState.Checking;

    public bool ShowConnectionNotice => ConnectionState is not MicrosoftTodoConnectionPresentationState.Connected
        and not MicrosoftTodoConnectionPresentationState.Checking;

    public bool ShowConnectButton => ConnectionState == MicrosoftTodoConnectionPresentationState.ConnectionRequired;

    public bool ShowRetryButton => ConnectionState == MicrosoftTodoConnectionPresentationState.ServiceUnavailable;

    public bool ShowRefreshButton => IsConnected;

    public bool ShowCloudConnectButton => _todoSyncService.UsesCloudConnection && ShowConnectButton;

    public bool ShowDisconnectButton => IsConnected && !string.IsNullOrWhiteSpace(AccountText);

    private string PlanRestrictionTitle => _usesServerSignIn ? "Import restricted by server" : "Personal plan required";

    public string AccountStatusText => ConnectionState switch
    {
        MicrosoftTodoConnectionPresentationState.Connected => $"Connected as {AccountText}",
        MicrosoftTodoConnectionPresentationState.ConnectionRequired => "Microsoft To Do disconnected",
        MicrosoftTodoConnectionPresentationState.KanbanSignInRequired => "Kanban Tasker sign-in required",
        MicrosoftTodoConnectionPresentationState.PlanRequired => PlanRestrictionTitle,
        MicrosoftTodoConnectionPresentationState.AccessLocked => "Microsoft To Do access unavailable",
        MicrosoftTodoConnectionPresentationState.ServiceUnavailable => "Microsoft To Do status unavailable",
        _ => "Checking connection..."
    };

    public string ConnectionNoticeTitle => ConnectionState switch
    {
        MicrosoftTodoConnectionPresentationState.ConnectionRequired => "Microsoft To Do needs to be connected",
        MicrosoftTodoConnectionPresentationState.KanbanSignInRequired => "Sign in to Kanban Tasker",
        MicrosoftTodoConnectionPresentationState.PlanRequired => _usesServerSignIn ? PlanRestrictionTitle : "Microsoft To Do requires Personal",
        MicrosoftTodoConnectionPresentationState.AccessLocked => "Microsoft To Do access is unavailable",
        _ => "Microsoft To Do status could not be verified"
    };

    public string ConnectionNoticeMessage => ConnectionState switch
    {
        MicrosoftTodoConnectionPresentationState.ConnectionRequired when HasCachedTasks => BuildCachedTasksMessage(includeNextAction: true),
        MicrosoftTodoConnectionPresentationState.ConnectionRequired => "Connect Microsoft To Do to browse and import tasks.",
        MicrosoftTodoConnectionPresentationState.KanbanSignInRequired => "Sign in to Kanban Tasker from Settings before viewing cloud Microsoft To Do tasks.",
        MicrosoftTodoConnectionPresentationState.PlanRequired when _usesServerSignIn =>
            (HasCachedTasks ? $"{BuildCachedTasksMessage(includeNextAction: false)} " : string.Empty)
            + "Your server does not allow this account to import Microsoft To Do tasks.",
        MicrosoftTodoConnectionPresentationState.PlanRequired when HasCachedTasks => $"{BuildCachedTasksMessage(includeNextAction: false)} Upgrade to Personal to refresh or import Microsoft To Do tasks.",
        MicrosoftTodoConnectionPresentationState.PlanRequired => "Microsoft To Do import is included with the Personal plan. Upgrade to browse, refresh, and import tasks.",
        MicrosoftTodoConnectionPresentationState.AccessLocked when HasCachedTasks => $"{BuildCachedTasksMessage(includeNextAction: false)} Workspace access is required to refresh or import tasks.",
        MicrosoftTodoConnectionPresentationState.AccessLocked => "Workspace access is required to browse, refresh, or import Microsoft To Do tasks.",
        MicrosoftTodoConnectionPresentationState.ServiceUnavailable when HasCachedTasks => $"Microsoft To Do status could not be verified. {BuildCachedTasksMessage(includeNextAction: false)}",
        _ => "Microsoft To Do is temporarily unavailable. Try again."
    };

    public string DisconnectedEmptyStateTitle => ConnectionState switch
    {
        MicrosoftTodoConnectionPresentationState.KanbanSignInRequired => "Sign in to Kanban Tasker",
        MicrosoftTodoConnectionPresentationState.PlanRequired => PlanRestrictionTitle,
        MicrosoftTodoConnectionPresentationState.AccessLocked => "Microsoft To Do access unavailable",
        MicrosoftTodoConnectionPresentationState.ServiceUnavailable => "Microsoft To Do unavailable",
        _ => "Connect Microsoft To Do"
    };

    public string DisconnectedEmptyStateMessage => ConnectionNoticeMessage;

    public string SelectedCountText => SelectedTasks.Count == 0
        ? "No tasks selected"
        : $"{SelectedTasks.Count} selected";

    public WorkspaceDto? DefaultWorkspace => UsesDestinationPaging ? _destinationWorkspace :
        Workspaces.FirstOrDefault(workspace => workspace.Id == _workspaceSelectionService.CurrentWorkspaceId) ??
        Workspaces.FirstOrDefault(workspace => workspace.Id == _settings.Get("MicrosoftTodoDefaultWorkspaceId", 0)) ??
        Workspaces.FirstOrDefault();

    public BoardDto? DefaultBoard => UsesDestinationPaging ? _destinationBoard :
        Boards.FirstOrDefault(board => board.Id == _settings.Get("MicrosoftTodoDefaultBoardId", 0)) ?? Boards.FirstOrDefault();

    public string DefaultColumn => _settings.Get("MicrosoftTodoDefaultColumn", string.Empty);

    public string DefaultPriority => _settings.Get("MicrosoftTodoDefaultPriority", "None");

    public bool MapImportantToHigh => _settings.Get("MicrosoftTodoMapImportantToHigh", true);

    public bool PreserveDates => _settings.Get("MicrosoftTodoPreserveDates", true);

    public async Task AddToKanbanAsync(MicrosoftTodoTaskCacheDto task, MicrosoftTodoAddOptions options)
    {
        if (!ValidateDestination(options)) return;
        if (!CanImport)
        {
            StatusText = "Connect Microsoft To Do before importing tasks.";
            return;
        }

        if (options.BoardId <= 0)
        {
            return;
        }

        if (!_taskImportOwners.TryGetValue(task, out var context)) return;
        IsBusy = true;
        try
        {
            _todoSyncService.CommitImportState(context, () => { });
            var result = await CopyToDestinationAsync(task, options, context);
            _todoSyncService.CommitImportState(context, () =>
            {
                StatusText = result.Success ? $"Imported \"{task.Title}\" to Kanban." : result.ErrorMessage ?? "Import failed.";
                SaveDefaults(options);
            });
            await LoadFromCacheAsync(context);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { TryCommitImportState(context, () => StatusText = NormalizeFailureMessage(ex)); }
        finally
        {
            IsBusy = false;
        }
    }

    public void UpdateSelection(MicrosoftTodoTaskCacheDto task, bool isSelected)
    {
        if (!ShowImportActions)
        {
            return;
        }

        var taskKey = GetTodoTaskKey(task);
        var selectedTask = SelectedTasks.FirstOrDefault(candidate =>
            string.Equals(GetTodoTaskKey(candidate), taskKey, StringComparison.Ordinal));

        if (isSelected && selectedTask == null)
        {
            var canonicalTask = Tasks.FirstOrDefault(candidate =>
                string.Equals(GetTodoTaskKey(candidate), taskKey, StringComparison.Ordinal)) ?? task;
            SelectedTasks.Add(canonicalTask);
        }
        else if (!isSelected && selectedTask != null)
        {
            SelectedTasks.Remove(selectedTask);
        }

        SyncFilteredTaskSelection(taskKey, isSelected);
        NotifyBulkCommands();
    }

    public async Task AddSelectedToKanbanAsync(MicrosoftTodoAddOptions options)
    {
        if (!ValidateDestination(options)) return;
        if (!CanImport)
        {
            StatusText = "Connect Microsoft To Do before importing tasks.";
            return;
        }

        if (SelectedTasks.Count == 0)
        {
            return;
        }

        var context = _importContext;
        if (context == null) return;
        var tasks = SelectedTasks.ToList();
        if (tasks.Any(task => !_taskImportOwners.TryGetValue(task, out var owner) || owner != context)) return;
        IsBusy = true;
        try
        {
            _todoSyncService.CommitImportState(context, () => { });
            var result = await AddToDestinationAsync(tasks, options, context);
            _todoSyncService.CommitImportState(context, () =>
            {
                SaveDefaults(options);
                StatusText = result.Failed == 0
                    ? $"Imported {result.Succeeded} Microsoft To Do task(s) to Kanban."
                    : $"Imported {result.Succeeded}; {result.Failed} need attention. {string.Join(" ", result.Messages.Take(2))}";
                ClearSelection();
            });
            await LoadFromCacheAsync(context);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { TryCommitImportState(context, () => StatusText = NormalizeFailureMessage(ex)); }
        finally { IsBusy = false; }
    }

    public void LoadBoards(WorkspaceDto? workspace)
    {
        _ = LoadBoardsAsync(workspace);
    }

    public async Task LoadBoardsAsync(WorkspaceDto? workspace)
    {
        if (UsesDestinationPaging)
        {
            await LoadDestinationBoardsAsync(workspace);
            return;
        }
        if (workspace == null)
        {
            Boards.Clear();
            ColumnOptions.Clear();
            return;
        }

        var context = _importContext;
        if (context == null || !Workspaces.Contains(workspace)) return;
        try
        {
            _todoSyncService.CommitImportState(context, () => { Boards.Clear(); ColumnOptions.Clear(); });
            var boards = await Task.Run(async () => (await _todoSyncService.GetImportBoardsAsync(workspace.Id, context))
                .OrderBy(board => board.Name)
                .ToList());

            _todoSyncService.CommitImportState(context, () =>
            {
                Boards.Clear();
                foreach (var board in boards)
                {
                    Boards.Add(board);
                }
            });

            var defaultBoard = DefaultBoard ?? Boards.FirstOrDefault();
            if (defaultBoard != null)
            {
                await LoadColumnsAsync(workspace, defaultBoard);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            TryCommitImportState(context, () => StatusText = $"Kanban boards could not be loaded. {ex.Message}");
        }
    }

    public async Task<bool> SetTodoCompletedAsync(MicrosoftTodoTaskCacheDto task, bool isCompleted)
    {
        if (!_taskImportOwners.TryGetValue(task, out var importOwner)) return false;
        var taskKey = GetTodoTaskKey(task);
        if (!_completingTaskKeys.Add(taskKey))
        {
            return false;
        }

        try
        {
            _todoSyncService.CommitImportState(importOwner, () => { });
            var result = await _todoSyncService.SetTodoCompletedAsync(task, isCompleted, importOwner);
            _todoSyncService.CommitImportState(importOwner, () =>
            {
                if (!result.Success)
                {
                    StatusText = result.ErrorMessage ?? "Microsoft To Do task status could not be updated.";
                    ApplyFilters();
                    return;
                }

                UpsertTodoTask(Tasks, result.Entity);
                if (importOwner != null) _taskImportOwners[result.Entity] = importOwner;
                StatusText = isCompleted
                    ? $"Completed \"{result.Entity.Title}\" in Microsoft To Do."
                    : $"Reopened \"{result.Entity.Title}\" in Microsoft To Do.";
                RefreshSyncSummary();
                ApplyFilters();
            });
            return result.Success;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            TryCommitImportState(importOwner, () => StatusText = NormalizeFailureMessage(ex));
            return false;
        }
        finally
        {
            _completingTaskKeys.Remove(taskKey);
        }
    }

    public void LoadColumns(WorkspaceDto? workspace, BoardDto? board)
    {
        _ = LoadColumnsAsync(workspace, board);
    }

    public async Task LoadColumnsAsync(WorkspaceDto? workspace, BoardDto? board)
    {
        if (UsesDestinationPaging)
        {
            await LoadDestinationColumnsAsync(workspace, board);
            return;
        }
        if (workspace == null || board == null)
        {
            ColumnOptions.Clear();
            return;
        }

        var context = _importContext;
        if (context == null || !Workspaces.Contains(workspace) || !Boards.Contains(board)) return;
        try
        {
            _todoSyncService.CommitImportState(context, ColumnOptions.Clear);
            var columns = await Task.Run(async () => (await _todoSyncService.GetImportColumnsAsync(workspace.Id, board.Id, context))
                .ToList());

            _todoSyncService.CommitImportState(context, () =>
            {
                ColumnOptions.Clear();
                foreach (var column in columns)
                {
                    ColumnOptions.Add(column);
                }

                if (!string.IsNullOrWhiteSpace(DefaultColumn) && ColumnOptions.Contains(DefaultColumn))
                {
                    var current = ColumnOptions.IndexOf(DefaultColumn);
                    if (current > 0)
                    {
                        ColumnOptions.Move(current, 0);
                    }
                }
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            TryCommitImportState(context, () => StatusText = $"Kanban columns could not be loaded. {ex.Message}");
        }
    }

    private async Task InitializeAsync()
    {
        if (_isInitialized)
        {
            var connectionMessage = ProcessConnectionReturn();
            await RefreshConnectionStateAsync();
            await LoadFromCacheAsync();
            if (IsSuccessfulConnectionReturn(connectionMessage) && IsConnected)
            {
                await RefreshAsync(force: true);
            }
            else if (string.IsNullOrWhiteSpace(connectionMessage))
            {
                StatusText = string.Empty;
            }
            return;
        }

        _isInitialized = true;
        var initialConnectionMessage = ProcessConnectionReturn();
        await RefreshConnectionStateAsync();
        await LoadFromCacheAsync();
        if (IsSuccessfulConnectionReturn(initialConnectionMessage) && IsConnected)
        {
            await RefreshAsync(force: true);
            return;
        }

        if (string.IsNullOrWhiteSpace(initialConnectionMessage))
        {
            StatusText = string.Empty;
        }

        if (IsConnected && _settings.Get("MicrosoftTodoSyncOnStartup", true))
        {
            QueueAutoRefreshIfNeeded();
        }
    }

    private string? ProcessConnectionReturn()
    {
        var message = _todoSyncService.ConsumeConnectionStatusMessage();
        if (string.IsNullOrWhiteSpace(message))
        {
            return null;
        }

        StatusText = message;
        return message;
    }

    private static bool IsSuccessfulConnectionReturn(string? message) =>
        !string.IsNullOrWhiteSpace(message) &&
        message.Contains("connected", StringComparison.OrdinalIgnoreCase);

    private void QueueAutoRefreshIfNeeded()
    {
        if (IsRefreshing || !ShouldAutoRefresh())
        {
            return;
        }

        s_autoRefreshAttemptedThisSession = true;
        _ = RefreshAsync(force: false);
    }

    private bool ShouldAutoRefresh()
    {
        if (SyncSummary.CachedTaskCount == 0)
        {
            return true;
        }

        if (!s_autoRefreshAttemptedThisSession)
        {
            return true;
        }

        if (SyncSummary.LastRefreshAt == null)
        {
            return true;
        }

        return DateTimeOffset.Now - SyncSummary.LastRefreshAt.Value >= AutoRefreshStaleAfter;
    }

    private async Task RefreshAsync(bool force)
    {
        if (IsBusy || IsRefreshing)
        {
            return;
        }

        try
        {
            IsRefreshing = true;
            if (force || Tasks.Count == 0)
            {
                StatusText = "Refreshing Microsoft To Do...";
            }

            await _todoSyncService.RefreshAsync();
            await LoadFromCacheAsync();
            await RefreshConnectionStateAsync();
            StatusText = $"{Tasks.Count} Microsoft To Do tasks available to import.";
        }
        catch (Exception ex)
        {
            StatusText = NormalizeFailureMessage(ex);
            await RefreshConnectionStateAsync();
            await LoadFromCacheAsync();
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    private async Task RetryConnectionAsync()
    {
        if (IsBusy || IsRefreshing)
        {
            return;
        }

        try
        {
            IsBusy = true;
            StatusText = "Checking Microsoft To Do...";
            await RefreshConnectionStateAsync();
            await LoadFromCacheAsync();
            StatusText = IsConnected ? "Microsoft To Do is connected." : string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshConnectionStateAsync()
    {
        try
        {
            var status = await _todoSyncService.GetConnectionStatusAsync();
            AccountText = status.IsConnected
                ? string.IsNullOrWhiteSpace(status.AccountName) ? "Microsoft To Do" : status.AccountName
                : string.Empty;

            ConnectionState = status.IsConnected
                ? MicrosoftTodoConnectionPresentationState.Connected
                : (status.RequiresMicrosoftSignIn ||
                   status.Code.Equals("microsoft_todo_connection_required", StringComparison.OrdinalIgnoreCase))
                    ? MicrosoftTodoConnectionPresentationState.ConnectionRequired
                    : MicrosoftTodoConnectionPresentationState.ServiceUnavailable;
        }
        catch (KanbanTasker.Api.Client.KanbanApiException ex) when (
            ex.StatusCode == System.Net.HttpStatusCode.PaymentRequired)
        {
            AccountText = string.Empty;
            ConnectionState = IsMicrosoftTodoPlanRequirement(ex)
                ? MicrosoftTodoConnectionPresentationState.PlanRequired
                : MicrosoftTodoConnectionPresentationState.AccessLocked;
        }
        catch (KanbanTasker.Api.Client.KanbanApiException ex) when (
            ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            AccountText = string.Empty;
            ConnectionState = MicrosoftTodoConnectionPresentationState.KanbanSignInRequired;
        }
        catch (KanbanTasker.Api.Client.KanbanApiException ex) when (
            ex.Code == "microsoft_todo_connection_required")
        {
            AccountText = string.Empty;
            ConnectionState = MicrosoftTodoConnectionPresentationState.ConnectionRequired;
        }
        catch (Exception ex) when (ex is KanbanTasker.Api.Client.KanbanApiException or
                                          KanbanTasker.Api.Client.KanbanApiUnavailableException or
                                          TimeoutException)
        {
            AccountText = string.Empty;
            ConnectionState = MicrosoftTodoConnectionPresentationState.ServiceUnavailable;
        }
        catch (Exception)
        {
            AccountText = string.Empty;
            ConnectionState = MicrosoftTodoConnectionPresentationState.ServiceUnavailable;
        }
    }

    private async Task ConnectAsync()
    {
        if (IsBusy || IsRefreshing)
        {
            return;
        }

        try
        {
            IsBusy = true;
            StatusText = _todoSyncService.UsesCloudConnection
                ? "Opening Microsoft To Do connection..."
                : "Opening Microsoft To Do sign-in...";
            await _todoSyncService.ConnectAsync();
            if (_todoSyncService.UsesCloudConnection)
            {
                StatusText = "Complete Microsoft To Do connection in the browser, then return here.";
            }
            else
            {
                await RefreshConnectionStateAsync();
                if (IsConnected)
                {
                    await _todoSyncService.RefreshAsync();
                    await LoadFromCacheAsync();
                    StatusText = $"{Tasks.Count} Microsoft To Do tasks available to import.";
                }
            }
        }
        catch (Exception ex)
        {
            StatusText = NormalizeFailureMessage(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task DisconnectAsync()
    {
        if (IsBusy || IsRefreshing)
        {
            return;
        }

        try
        {
            IsBusy = true;
            StatusText = "Disconnecting Microsoft To Do...";
            await _todoSyncService.DisconnectAsync();
            Tasks.Clear();
            FilteredTasks.Clear();
            FilteredTaskItems.Clear();
            SelectedTasks.Clear();
            Lists.Clear();
            ListOptions.Clear();
            ListOptions.Add("All");
            SelectedTask = null;
            SyncSummary = new MicrosoftTodoSyncSummaryDto();
            AccountText = string.Empty;
            ConnectionState = MicrosoftTodoConnectionPresentationState.ConnectionRequired;
            StatusText = "Microsoft To Do disconnected. Imported Kanban tasks were not changed.";
            NotifyBulkCommands();
        }
        catch (Exception ex)
        {
            StatusText = NormalizeFailureMessage(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task CopySelectedAsync()
    {
        await AddSelectedToKanbanAsync(BuildDefaultOptions());
    }

    private async Task LoadFromCacheAsync(MicrosoftTodoImportContext? context = null)
    {
        try
        {
            context ??= _todoSyncService.CaptureImportContext();
            _todoSyncService.CommitImportState(context, () =>
            {
                if (_importContext == context) return;
                ClearDestinationPages();
                Workspaces.Clear();
                Tasks.Clear();
                FilteredTasks.Clear();
                FilteredTaskItems.Clear();
                SelectedTasks.Clear();
                SelectedTask = null;
                _taskImportOwners.Clear();
                _importContext = context;
            });
            var pagedDestinations = _todoSyncService is Services.IClientTodoDestinationReader reader &&
                await reader.SupportsDestinationPagingAsync(context);
            _todoSyncService.CommitImportState(context, () => { });
            var snapshot = await Task.Run(() => BuildCacheSnapshotAsync(context, pagedDestinations));
            _todoSyncService.CommitImportState(context, () =>
            {
                if (_importContext != context)
                {
                    Tasks.Clear();
                    FilteredTasks.Clear();
                    FilteredTaskItems.Clear();
                    SelectedTasks.Clear();
                    SelectedTask = null;
                }
                _importContext = context;
                ClearDestinationPages();
                UsesDestinationPaging = pagedDestinations;
                _taskImportOwners.Clear();
                ApplyCacheSnapshot(snapshot);
                foreach (var task in Tasks.Concat(FilteredTasks).Concat(SelectedTasks).Concat(FilteredTaskItems.Select(item => item.Task)))
                    _taskImportOwners[task] = context;
            });
            if (pagedDestinations) await LoadDestinationWorkspacesAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (context is null) return;
            TryCommitImportState(context, () =>
            {
                ClearDestinationPages();
                Workspaces.Clear();
                DestinationError = StatusText = "Kanban destinations could not load. Refresh to retry.";
            });
        }
    }

    private void TryCommitImportState(MicrosoftTodoImportContext context, Action action)
    {
        try { _todoSyncService.CommitImportState(context, action); }
        catch (OperationCanceledException) { }
    }

    private async Task<MicrosoftTodoCacheSnapshot> BuildCacheSnapshotAsync(MicrosoftTodoImportContext context, bool pagedDestinations = false)
    {
        var workspaces = new List<WorkspaceDto>();
        var boards = new List<BoardDto>();
        var columns = new List<string>();
        var boardLoadError = string.Empty;
        try
        {
            if (pagedDestinations)
                return new([], [], _todoSyncService.GetCachedLists().ToList(), _todoSyncService.GetCachedTasks().ToList(),
                    _todoSyncService.GetSyncSummary(), [], string.Empty);
            workspaces = (await _todoSyncService.GetImportWorkspacesAsync(context)).OrderBy(workspace => workspace.Name).ToList();
            var defaultWorkspace = workspaces.FirstOrDefault(workspace => workspace.Id == _workspaceSelectionService.CurrentWorkspaceId) ??
                workspaces.FirstOrDefault(workspace => workspace.Id == _settings.Get("MicrosoftTodoDefaultWorkspaceId", 0)) ??
                workspaces.FirstOrDefault();
            if (defaultWorkspace == null)
            {
                throw new InvalidOperationException("Create a Kanban workspace before importing Microsoft To Do tasks.");
            }

            boards = (await _todoSyncService.GetImportBoardsAsync(defaultWorkspace.Id, context)).OrderBy(board => board.Name).ToList();
            var defaultBoardId = _settings.Get("MicrosoftTodoDefaultBoardId", 0);
            var defaultBoard = boards.FirstOrDefault(board => board.Id == defaultBoardId) ?? boards.FirstOrDefault();
            if (defaultBoard != null)
            {
                columns = (await _todoSyncService.GetImportColumnsAsync(defaultWorkspace.Id, defaultBoard.Id, context))
                    .ToList();

                var defaultColumn = _settings.Get("MicrosoftTodoDefaultColumn", string.Empty);
                if (!string.IsNullOrWhiteSpace(defaultColumn) && columns.Contains(defaultColumn))
                {
                    columns.Remove(defaultColumn);
                    columns.Insert(0, defaultColumn);
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            boardLoadError = $"Kanban destinations could not be loaded. {ex.Message}";
        }

        return new MicrosoftTodoCacheSnapshot(
            workspaces,
            boards,
            _todoSyncService.GetCachedLists().ToList(),
            _todoSyncService.GetCachedTasks().ToList(),
            _todoSyncService.GetSyncSummary(),
            columns,
            boardLoadError);
    }

    private void ApplyCacheSnapshot(MicrosoftTodoCacheSnapshot snapshot)
    {
        ReplaceCollection(Workspaces, snapshot.Workspaces, workspace => workspace.Id);
        ReplaceCollection(Boards, snapshot.Boards, board => board.Id);
        ReplaceCollection(Lists, snapshot.Lists, list => list.ExternalListId);

        var listOptions = snapshot.Lists
            .Select(list => list.DisplayName)
            .Where(displayName => !string.IsNullOrWhiteSpace(displayName))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Prepend("All")
            .ToList();
        ReplaceCollection(ListOptions, listOptions, option => option, StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(SelectedList) || !ListOptions.Contains(SelectedList))
        {
            SelectedList = "All";
        }
        else
        {
            OnPropertyChanged(nameof(SelectedList));
        }

        ReplaceTodoTasks(Tasks, snapshot.Tasks);

        ReplaceCollection(ColumnOptions, snapshot.DefaultColumnNames, column => column, StringComparer.OrdinalIgnoreCase);

        SyncSummary = snapshot.SyncSummary;
        OnPropertyChanged(nameof(SyncSummaryText));
        OnPropertyChanged(nameof(LastRefreshText));
        ApplyFilters();

        if (!string.IsNullOrWhiteSpace(snapshot.BoardLoadError))
        {
            StatusText = snapshot.BoardLoadError;
        }
    }

    private void ApplyFilters()
    {
        var query = Tasks.AsEnumerable();
        if (!ShowCompleted)
        {
            query = query.Where(task => !task.Status.Equals("completed", StringComparison.OrdinalIgnoreCase));
        }

        if (SelectedList != "All")
        {
            query = query.Where(task => task.ExternalListName == SelectedList);
        }

        if (TodayOnly)
        {
            var today = DateTimeOffset.Now.Date;
            query = query.Where(task => task.DueAt?.Date == today);
        }

        if (ImportantOnly)
        {
            query = query.Where(task => task.Importance.Equals("high", StringComparison.OrdinalIgnoreCase));
        }

        if (PlannedOnly)
        {
            query = query.Where(task => task.DueAt != null || task.StartAt != null || task.ReminderAt != null);
        }

        if (!string.IsNullOrWhiteSpace(Query))
        {
            var needle = Query.Trim();
            query = query.Where(task =>
                task.Title.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                task.Body.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                task.Categories.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                task.ExternalListName.Contains(needle, StringComparison.OrdinalIgnoreCase));
        }

        var filtered = query
            .OrderBy(task => task.DueAt ?? DateTimeOffset.MaxValue)
            .ThenBy(task => task.Title)
            .ToList();
        ReplaceTodoTasks(FilteredTasks, filtered);
        ReconcileFilteredTaskItems();

        SelectedTask = SelectedTask == null
            ? null
            : FilteredTasks.FirstOrDefault(task => HasSameTodoIdentity(task, SelectedTask));
    }

    private void ClearSelection()
    {
        SelectedTasks.Clear();
        SyncFilteredTaskSelections();
        NotifyBulkCommands();
    }

    private void NotifyBulkCommands()
    {
        OnPropertyChanged(nameof(HasSelectedTasks));
        OnPropertyChanged(nameof(SelectedCountText));
        (CopySelectedCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
        (ClearSelectionCommand as CommunityToolkit.Mvvm.Input.RelayCommand)?.NotifyCanExecuteChanged();
    }

    private void NotifyConnectionStateChanged()
    {
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(CanRefresh));
        OnPropertyChanged(nameof(ShowImportActions));
        OnPropertyChanged(nameof(ShowTaskWorkspace));
        OnPropertyChanged(nameof(ShowDisconnectedEmptyState));
        OnPropertyChanged(nameof(ShowConnectionNotice));
        OnPropertyChanged(nameof(ShowConnectButton));
        OnPropertyChanged(nameof(ShowCloudConnectButton));
        OnPropertyChanged(nameof(ShowRetryButton));
        OnPropertyChanged(nameof(ShowRefreshButton));
        OnPropertyChanged(nameof(ShowDisconnectButton));
        OnPropertyChanged(nameof(AccountStatusText));
        OnPropertyChanged(nameof(ConnectionNoticeTitle));
        OnPropertyChanged(nameof(ConnectionNoticeMessage));
        OnPropertyChanged(nameof(DisconnectedEmptyStateTitle));
        OnPropertyChanged(nameof(DisconnectedEmptyStateMessage));
        OnPropertyChanged(nameof(SyncSummaryText));
        OnPropertyChanged(nameof(SummaryTitle));
        OnPropertyChanged(nameof(SummaryDescription));
        NotifyImportAvailabilityChanged();
        (ConnectCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
        (RefreshCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
        (RetryConnectionCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
        (DisconnectCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
    }

    private void NotifyCachePresentationChanged()
    {
        OnPropertyChanged(nameof(HasCachedTasks));
        OnPropertyChanged(nameof(ShowTaskWorkspace));
        OnPropertyChanged(nameof(ShowDisconnectedEmptyState));
        OnPropertyChanged(nameof(ConnectionNoticeMessage));
        OnPropertyChanged(nameof(DisconnectedEmptyStateMessage));
        OnPropertyChanged(nameof(SummaryDescription));
    }

    private void NotifyImportAvailabilityChanged()
    {
        OnPropertyChanged(nameof(CanImport));
        OnPropertyChanged(nameof(CanRefresh));
        foreach (var item in FilteredTaskItems)
        {
            item.SetImportEnabledFromOwner(CanImport);
        }
        (CopySelectedCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
    }

    private MicrosoftTodoAddOptions BuildDefaultOptions()
    {
        var workspace = DefaultWorkspace;
        var board = DefaultBoard;
        return new MicrosoftTodoAddOptions
        {
            WorkspaceId = workspace?.Id ?? 0,
            BoardId = board?.Id ?? 0,
            ColumnName = ColumnOptions.FirstOrDefault() ?? string.Empty,
            Priority = DefaultPriority,
            MapImportantToHigh = MapImportantToHigh,
            PreserveDates = PreserveDates
        };
    }

    private void SaveDefaults(MicrosoftTodoAddOptions options)
    {
        _settings.Set("MicrosoftTodoDefaultWorkspaceId", options.WorkspaceId);
        _settings.Set("MicrosoftTodoDefaultBoardId", options.BoardId);
        _settings.Set("MicrosoftTodoDefaultColumn", options.ColumnName);
        _settings.Set("MicrosoftTodoDefaultPriority", options.Priority);
        _settings.Set("MicrosoftTodoMapImportantToHigh", options.MapImportantToHigh);
        _settings.Set("MicrosoftTodoPreserveDates", options.PreserveDates);
    }

    private async Task RunBusyAsync(Func<Task> action)
    {
        if (IsBusy)
        {
            return;
        }

        try
        {
            IsBusy = true;
            await action();
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
        }
        finally
        {
            IsBusy = false;
            NotifyBulkCommands();
        }
    }

    private void RefreshSyncSummary()
    {
        SyncSummary = _todoSyncService.GetSyncSummary();
        OnPropertyChanged(nameof(SyncSummaryText));
        OnPropertyChanged(nameof(LastRefreshText));
    }

    private void ReplaceTodoTasks(
        ObservableCollection<MicrosoftTodoTaskCacheDto> target,
        IReadOnlyList<MicrosoftTodoTaskCacheDto> source)
    {
        ReplaceCollection(target, source, GetTodoTaskKey, StringComparer.Ordinal, HasSameTodoContent);
        ReconcileSelectedTasks();
    }

    private void ReconcileSelectedTasks()
    {
        var selectedKeys = SelectedTasks
            .Select(GetTodoTaskKey)
            .ToHashSet(StringComparer.Ordinal);
        var selectedTasks = Tasks
            .Where(task => selectedKeys.Contains(GetTodoTaskKey(task)))
            .ToList();

        ReplaceCollection(SelectedTasks, selectedTasks, GetTodoTaskKey);
        SyncFilteredTaskSelections();
        NotifyBulkCommands();
    }

    private void ReconcileFilteredTaskItems()
    {
        var selectedKeys = SelectedTasks
            .Select(GetTodoTaskKey)
            .ToHashSet(StringComparer.Ordinal);
        var taskItems = FilteredTasks
            .Select(task => new MicrosoftTodoTaskItemViewModel(
                task,
                selectedKeys.Contains(GetTodoTaskKey(task)),
                ShowImportActions,
                CanImport,
                UpdateSelection))
            .ToList();

        ReplaceCollection(
            FilteredTaskItems,
            taskItems,
            item => GetTodoTaskKey(item.Task),
            StringComparer.Ordinal,
            HasSameTodoTaskItemContent);
    }

    private void SyncFilteredTaskSelections()
    {
        var selectedKeys = SelectedTasks
            .Select(GetTodoTaskKey)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var item in FilteredTaskItems)
        {
            item.SetSelectionFromOwner(selectedKeys.Contains(GetTodoTaskKey(item.Task)));
        }
    }

    private void SyncFilteredTaskSelection(string taskKey, bool isSelected)
    {
        foreach (var item in FilteredTaskItems.Where(item =>
                     string.Equals(GetTodoTaskKey(item.Task), taskKey, StringComparison.Ordinal)))
        {
            item.SetSelectionFromOwner(isSelected);
        }
    }

    private static bool HasSameTodoTaskItemContent(
        MicrosoftTodoTaskItemViewModel left,
        MicrosoftTodoTaskItemViewModel right) =>
        left.IsSelectedForImport == right.IsSelectedForImport &&
        left.IsImportAvailable == right.IsImportAvailable &&
        left.IsImportEnabled == right.IsImportEnabled &&
        HasSameTodoContent(left.Task, right.Task);

    private static void UpsertTodoTask(ObservableCollection<MicrosoftTodoTaskCacheDto> target, MicrosoftTodoTaskCacheDto task)
    {
        var key = GetTodoTaskKey(task);
        for (var index = 0; index < target.Count; index++)
        {
            if (string.Equals(GetTodoTaskKey(target[index]), key, StringComparison.Ordinal))
            {
                target[index] = task;
                return;
            }
        }

        target.Add(task);
    }

    private static void ReplaceCollection<TItem, TKey>(
        ObservableCollection<TItem> target,
        IReadOnlyList<TItem> source,
        Func<TItem, TKey> keySelector,
        IEqualityComparer<TKey>? comparer = null,
        Func<TItem, TItem, bool>? itemEquals = null)
        where TKey : notnull
    {
        comparer ??= EqualityComparer<TKey>.Default;
        itemEquals ??= EqualityComparer<TItem>.Default.Equals;
        var index = 0;
        while (index < source.Count)
        {
            var sourceItem = source[index];
            var sourceKey = keySelector(sourceItem);
            if (index < target.Count && comparer.Equals(keySelector(target[index]), sourceKey))
            {
                if (!itemEquals(target[index], sourceItem))
                {
                    target[index] = sourceItem;
                }

                index++;
                continue;
            }

            var existingIndex = -1;
            for (var candidateIndex = index + 1; candidateIndex < target.Count; candidateIndex++)
            {
                if (comparer.Equals(keySelector(target[candidateIndex]), sourceKey))
                {
                    existingIndex = candidateIndex;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                target.Move(existingIndex, index);
                if (!itemEquals(target[index], sourceItem))
                {
                    target[index] = sourceItem;
                }
            }
            else
            {
                target.Insert(index, sourceItem);
            }

            index++;
        }

        while (target.Count > source.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }

    private static string GetTodoTaskKey(MicrosoftTodoTaskCacheDto task)
    {
        if (!string.IsNullOrWhiteSpace(task.ExternalTaskId))
        {
            return $"{task.ExternalListId}:{task.ExternalTaskId}";
        }

        return task.Id.ToString();
    }

    private static bool HasSameTodoIdentity(MicrosoftTodoTaskCacheDto left, MicrosoftTodoTaskCacheDto right) =>
        string.Equals(GetTodoTaskKey(left), GetTodoTaskKey(right), StringComparison.Ordinal);

    private static bool HasSameTodoContent(MicrosoftTodoTaskCacheDto left, MicrosoftTodoTaskCacheDto right) =>
        left.Id == right.Id &&
        string.Equals(left.AccountName, right.AccountName, StringComparison.Ordinal) &&
        string.Equals(left.ExternalListId, right.ExternalListId, StringComparison.Ordinal) &&
        string.Equals(left.ExternalListName, right.ExternalListName, StringComparison.Ordinal) &&
        string.Equals(left.ExternalTaskId, right.ExternalTaskId, StringComparison.Ordinal) &&
        string.Equals(left.ETag, right.ETag, StringComparison.Ordinal) &&
        string.Equals(left.Title, right.Title, StringComparison.Ordinal) &&
        string.Equals(left.Body, right.Body, StringComparison.Ordinal) &&
        string.Equals(left.Importance, right.Importance, StringComparison.Ordinal) &&
        string.Equals(left.Status, right.Status, StringComparison.Ordinal) &&
        string.Equals(left.Categories, right.Categories, StringComparison.Ordinal) &&
        left.CreatedAt == right.CreatedAt &&
        left.LastModifiedAt == right.LastModifiedAt &&
        left.StartAt == right.StartAt &&
        left.DueAt == right.DueAt &&
        left.ReminderAt == right.ReminderAt &&
        left.IsReminderOn == right.IsReminderOn &&
        left.ChecklistCount == right.ChecklistCount &&
        left.CompletedChecklistCount == right.CompletedChecklistCount;

    private sealed record MicrosoftTodoCacheSnapshot(
        IReadOnlyList<WorkspaceDto> Workspaces,
        IReadOnlyList<BoardDto> Boards,
        IReadOnlyList<MicrosoftTodoListCacheDto> Lists,
        IReadOnlyList<MicrosoftTodoTaskCacheDto> Tasks,
        MicrosoftTodoSyncSummaryDto SyncSummary,
        IReadOnlyList<string> DefaultColumnNames,
        string BoardLoadError);

    private string BuildCachedTasksMessage(bool includeNextAction)
    {
        var count = SyncSummary.CachedTaskCount;
        var timestamp = SyncSummary.LastRefreshAt?.LocalDateTime;
        var message = timestamp == null
            ? $"Showing {count} cached task(s). Refresh time unavailable."
            : $"Showing {count} cached task(s) from {timestamp.Value:g}.";
        return includeNextAction ? $"{message} Connect to refresh or import tasks." : message;
    }

    private string NormalizeFailureMessage(Exception ex)
    {
        if (ex is KanbanTasker.Api.Client.KanbanApiException { Code: "microsoft_todo_connection_required" })
        {
            return "Connect Microsoft To Do before browsing cloud To Do tasks.";
        }

        if (ex is KanbanTasker.Api.Client.KanbanApiException { Code: "microsoft_todo_connection_unavailable" })
        {
            return "Microsoft To Do connection is unavailable in this environment.";
        }

        if (ex is KanbanTasker.Api.Client.KanbanApiException
            {
                StatusCode: System.Net.HttpStatusCode.PaymentRequired
            } paymentRequired)
        {
            if (_usesServerSignIn) return "Your server restricts Microsoft To Do access for this account.";
            return IsMicrosoftTodoPlanRequirement(paymentRequired)
                ? "Microsoft To Do import is included with the Personal plan."
                : "Cloud Microsoft To Do requires workspace access. Check your subscription, then try again.";
        }

        if (ex is KanbanTasker.Api.Client.KanbanApiException { StatusCode: System.Net.HttpStatusCode.ServiceUnavailable } ||
            ex is KanbanTasker.Api.Client.KanbanApiUnavailableException ||
            ex is TimeoutException)
        {
            return "Microsoft To Do could not reach the cloud service. Check your connection and try again.";
        }

        return ex.Message;
    }

    private static bool IsMicrosoftTodoPlanRequirement(KanbanTasker.Api.Client.KanbanApiException exception) =>
        string.Equals(exception.Feature, "integrations.microsoft_todo", StringComparison.OrdinalIgnoreCase);
}
