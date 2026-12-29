using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Models.Common;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardsViewModel : Observable, IDisposable
{
    private readonly IBoardServices _boardServices;
    private readonly IBoardReadService _boardReadService;
    private readonly ITaskServices _taskServices;
    private readonly ITagServices _tagServices;
    private readonly IListServices _listServices;
    private readonly ISettingsService _settings;
    private readonly IBackendAvailabilityService _backendAvailabilityService;
    private readonly IClientBillingService _billingService;
    private readonly IWorkspaceSelectionService _workspaceSelectionService;
    private readonly IWorkspaceDataModeService _dataModeService;
    private readonly INavigationService _navigationService;
    private readonly KanbanApiClient _apiClient;
    private readonly ITaskActivityRefreshNotifier _taskActivityRefreshNotifier;
    private readonly ILocalWorkspaceDataRefreshNotifier _localWorkspaceDataRefreshNotifier;
    private readonly IRecentTaskActivityContextStore _recentTaskActivityContextStore;
    private readonly ILocalDataPathService? _localDataPathService;
    private readonly IAgendaChecklistSessionFactory? _checklistSessions;
    private readonly IBackendSessionService? _backendSession;
    private ObservableCollection<BoardViewModel> _boardList = [];
    private BoardViewModel? _currentBoard;
    private string _boardEditorName = string.Empty;
    private string _statusText = string.Empty;
    private string _navigationNotice = string.Empty;
    private CloudRecoveryKind _cloudRecovery = CloudRecoveryKind.None;
    private bool _isBoardsPaneOpen;
    private bool _isLoading;
    private bool _hasLoaded;
    private PlanLimitRequest? _pendingPlanLimit;
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private int _loadVersion;
    private CancellationTokenSource? _loadCts;
    private static readonly TimeSpan LoadLockTimeout = TimeSpan.FromSeconds(20);

    public event EventHandler? CurrentBoardChanged;

    public BoardsViewModel(
        IBoardServices boardServices,
        IBoardReadService boardReadService,
        ITaskServices taskServices,
        ITagServices tagServices,
        IListServices listServices,
        ISettingsService settings,
        IBackendAvailabilityService backendAvailabilityService,
        IClientBillingService billingService,
        IWorkspaceSelectionService workspaceSelectionService,
        IWorkspaceDataModeService dataModeService,
        INavigationService navigationService,
        KanbanApiClient apiClient,
        ITaskActivityRefreshNotifier taskActivityRefreshNotifier,
        ILocalWorkspaceDataRefreshNotifier localWorkspaceDataRefreshNotifier,
        IRecentTaskActivityContextStore recentTaskActivityContextStore,
        ILocalDataPathService? localDataPathService = null,
        IBackendSessionService? backendSession = null,
        IAgendaChecklistSessionFactory? checklistSessions = null)
    {
        _boardServices = boardServices;
        _boardReadService = boardReadService;
        _taskServices = taskServices;
        _tagServices = tagServices;
        _listServices = listServices;
        _settings = settings;
        _backendAvailabilityService = backendAvailabilityService;
        _billingService = billingService;
        _workspaceSelectionService = workspaceSelectionService;
        _dataModeService = dataModeService;
        _navigationService = navigationService;
        _apiClient = apiClient;
        _taskActivityRefreshNotifier = taskActivityRefreshNotifier;
        _localWorkspaceDataRefreshNotifier = localWorkspaceDataRefreshNotifier;
        _recentTaskActivityContextStore = recentTaskActivityContextStore;
        _localDataPathService = localDataPathService;
        _backendSession = backendSession;
        _checklistSessions = checklistSessions;
        InitializeBoardPaging();
        if (_backendSession is not null) _backendSession.SessionChanged += BoardSessionChanged;
        IsBoardsPaneOpen = true;

        CreateBoardCommand = new AsyncRelayCommand(CreateBoardAsync, () => !HasLoadError && !IsLoading && !HasBlockingRecovery);
        DeleteSelectedBoardCommand = new AsyncRelayCommand(DeleteSelectedBoardAsync, () => CurrentBoard != null);
        RenameSelectedBoardCommand = new AsyncRelayCommand(RenameSelectedBoardAsync, () => CurrentBoard != null);
        LoadedCommand = new AsyncRelayCommand(InitializeBoardsAsync);
        RetryLoadCommand = new AsyncRelayCommand(RetryLoadBoardsAsync);
        OpenAccountPlanCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(OpenAccountPlan);
        ContinueLocallyCommand = new AsyncRelayCommand(ContinueLocallyAsync, () => ShowCloudSessionRecovery && !IsLoading);
        _workspaceSelectionService.SelectedWorkspaceChanged += WorkspaceSelectionService_SelectedWorkspaceChanged;
        _dataModeService.ModeChanged += WorkspaceDataModeService_ModeChanged;
        _taskActivityRefreshNotifier.TaskActivityChanged += TaskActivityRefreshNotifier_TaskActivityChanged;
        _localWorkspaceDataRefreshNotifier.LocalWorkspaceDataChanged += LocalWorkspaceDataRefreshNotifier_LocalWorkspaceDataChanged;
    }

    public void Dispose()
    {
        _boardQueryDelay?.Cancel();
        BoardPages.Dispose();
        foreach (var board in BoardList) board.CancelPagedReads();
        CurrentBoard?.CancelPagedReads();
        if (_backendSession is not null) _backendSession.SessionChanged -= BoardSessionChanged;
        Interlocked.Increment(ref _loadVersion);
        Interlocked.Exchange(ref _loadCts, null)?.Cancel();
        _workspaceSelectionService.SelectedWorkspaceChanged -= WorkspaceSelectionService_SelectedWorkspaceChanged;
        _dataModeService.ModeChanged -= WorkspaceDataModeService_ModeChanged;
        _taskActivityRefreshNotifier.TaskActivityChanged -= TaskActivityRefreshNotifier_TaskActivityChanged;
        _localWorkspaceDataRefreshNotifier.LocalWorkspaceDataChanged -= LocalWorkspaceDataRefreshNotifier_LocalWorkspaceDataChanged;
    }

    private async void TaskActivityRefreshNotifier_TaskActivityChanged(object? sender, TaskActivityChangedEventArgs e)
    {
        if (CurrentBoard is not { } board)
        {
            return;
        }

        await board.RefreshActivityIfOpenAsync(e.TaskId);
    }

    private async void WorkspaceSelectionService_SelectedWorkspaceChanged(object? sender, EventArgs e)
    {
        await RetryLoadBoardsAsync();
    }

    private async void LocalWorkspaceDataRefreshNotifier_LocalWorkspaceDataChanged(object? sender, EventArgs e)
    {
        await RetryLoadBoardsAsync();
    }

    private void WorkspaceDataModeService_ModeChanged(object? sender, EventArgs e)
    {
        ClearBoardPaging();
        _hasLoaded = false;
        CloudRecovery = CloudRecoveryKind.None;
        StatusText = string.Empty;
        BoardList = [];
        CurrentBoard = null;
        _loadCts?.Cancel();
    }

    public ICommand CreateBoardCommand { get; }
    public ICommand DeleteSelectedBoardCommand { get; }
    public ICommand RenameSelectedBoardCommand { get; }
    public ICommand LoadedCommand { get; }
    public ICommand RetryLoadCommand { get; }
    public ICommand OpenAccountPlanCommand { get; }
    public IAsyncRelayCommand ContinueLocallyCommand { get; }

    public PlanLimitRequest? TakePendingPlanLimit()
    {
        var request = _pendingPlanLimit;
        _pendingPlanLimit = null;
        return request;
    }

    public ObservableCollection<BoardViewModel> BoardList
    {
        get => _boardList;
        set
        {
            if (SetProperty(ref _boardList, value))
            {
                OnPropertyChanged(nameof(IsBoardListEmpty));
            }
        }
    }

    public BoardViewModel? CurrentBoard
    {
        get => _currentBoard;
        set
        {
            if (SetProperty(ref _currentBoard, value))
            {
                OnPropertyChanged(nameof(IsBoardSelected));
                BoardEditorName = value?.Board.Name ?? string.Empty;
                ((AsyncRelayCommand)DeleteSelectedBoardCommand).NotifyCanExecuteChanged();
                ((AsyncRelayCommand)RenameSelectedBoardCommand).NotifyCanExecuteChanged();
                CurrentBoardChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public bool IsBoardListEmpty => !IsLoading && BoardList.Count < 1;
    public bool IsBoardSelected => CurrentBoard != null;
    public bool HasLoadError => !string.IsNullOrWhiteSpace(StatusText);
    public bool HasNavigationNotice => !string.IsNullOrWhiteSpace(NavigationNotice);
    public bool ShowCloudSessionRecovery => _cloudRecovery is
        CloudRecoveryKind.SignInRequired or
        CloudRecoveryKind.AccessEnded or
        CloudRecoveryKind.EnvironmentAccessDenied;
    public bool HasBlockingRecovery => _cloudRecovery != CloudRecoveryKind.None;
    private string AccountLabel => _backendSession?.UsesServerSignIn == true ? "Account" : "Account & plan";
    public string LoadErrorActionText => _cloudRecovery is CloudRecoveryKind.AccessEnded or CloudRecoveryKind.EnvironmentAccessDenied
        ? $"Open {AccountLabel}"
        : "Retry";
    public ICommand LoadErrorActionCommand => _cloudRecovery is CloudRecoveryKind.AccessEnded or CloudRecoveryKind.EnvironmentAccessDenied
        ? OpenAccountPlanCommand
        : RetryLoadCommand;
    public string CloudRecoveryTitle => _cloudRecovery switch
    {
        CloudRecoveryKind.SignInRequired => "Sign in to use your cloud workspace",
        CloudRecoveryKind.AccessEnded => "Cloud workspace access needs attention",
        CloudRecoveryKind.EnvironmentAccessDenied => "Environment access restricted",
        _ => "Cloud workspace access needs attention"
    };

    public string CloudRecoveryText => _cloudRecovery switch
    {
        CloudRecoveryKind.SignInRequired => "This device is set to use your Kanban cloud workspace, but your sign-in expired.",
        CloudRecoveryKind.AccessEnded when _backendSession?.UsesServerSignIn == true =>
            "Open Account to check your server access, or continue locally on this device.",
        CloudRecoveryKind.AccessEnded => "Kanban Tasker could not confirm active cloud access. Open Account & plan to refresh billing, renew access, or move this device to local mode.",
        CloudRecoveryKind.EnvironmentAccessDenied => CloudEnvironmentAccessDeniedException.SafeMessage,
        _ => $"Open {AccountLabel} to refresh cloud access, or continue locally on this device."
    };

    public string BoardEditorName
    {
        get => _boardEditorName;
        set => SetProperty(ref _boardEditorName, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (SetProperty(ref _statusText, value))
            {
                OnPropertyChanged(nameof(HasLoadError));
                ((AsyncRelayCommand)CreateBoardCommand).NotifyCanExecuteChanged();
            }
        }
    }

    public string NavigationNotice
    {
        get => _navigationNotice;
        private set
        {
            if (SetProperty(ref _navigationNotice, value))
            {
                OnPropertyChanged(nameof(HasNavigationNotice));
            }
        }
    }

    private CloudRecoveryKind CloudRecovery
    {
        get => _cloudRecovery;
        set
        {
            if (_cloudRecovery == value)
            {
                return;
            }

            _cloudRecovery = value;
            OnPropertyChanged(nameof(ShowCloudSessionRecovery));
            OnPropertyChanged(nameof(HasBlockingRecovery));
            OnPropertyChanged(nameof(CloudRecoveryTitle));
            OnPropertyChanged(nameof(CloudRecoveryText));
            OnPropertyChanged(nameof(LoadErrorActionText));
            OnPropertyChanged(nameof(LoadErrorActionCommand));
            ((AsyncRelayCommand)CreateBoardCommand).NotifyCanExecuteChanged();
            ContinueLocallyCommand.NotifyCanExecuteChanged();
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(IsBoardListEmpty));
                ((AsyncRelayCommand)CreateBoardCommand).NotifyCanExecuteChanged();
                ContinueLocallyCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsBoardsPaneOpen
    {
        get => _isBoardsPaneOpen;
        set => SetProperty(ref _isBoardsPaneOpen, value);
    }

    private async Task InitializeBoardsAsync()
    {
        if (_hasLoaded)
        {
            return;
        }

        await LoadBoardsAsync(force: false);
    }

    private sealed record BoardLoadOwner(WorkspaceDataMode Mode, ClientBillingAccountContext Account);

    private BoardLoadOwner CaptureBoardLoadOwner()
    {
        var generation = _backendSession?.AuthenticationGeneration ?? 0;
        return new(_dataModeService.CurrentMode, new(_backendSession?.GetRememberedUser()?.Id, generation));
    }

    private bool IsBoardLoadOwnerCurrent(BoardLoadOwner owner) => owner == CaptureBoardLoadOwner();

    private async Task LoadBoardsAsync(bool force, BoardLoadOwner? owner = null)
    {
        owner ??= CaptureBoardLoadOwner();
        void VerifyOwner()
        {
            if (!IsBoardLoadOwnerCurrent(owner)) throw new OperationCanceledException("The board load account changed.");
        }
        var loadVersion = Interlocked.Increment(ref _loadVersion);
        var setLoading = false;
        var lockTaken = false;
        var loadCts = new CancellationTokenSource();
        var previousLoad = Interlocked.Exchange(ref _loadCts, loadCts);
        previousLoad?.Cancel();
        var cancellationToken = loadCts.Token;

        try
        {
            lockTaken = await _loadLock.WaitAsync(LoadLockTimeout, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(Volatile.Read(ref _loadCts), loadCts))
            {
                Interlocked.CompareExchange(ref _loadCts, null, loadCts);
            }

            loadCts.Dispose();
            return;
        }

        if (!lockTaken)
        {
            if (IsBoardLoadOwnerCurrent(owner) && loadVersion == Volatile.Read(ref _loadVersion))
            {
                StatusText = "Cloud workspace is still loading. Try again in a moment.";
                IsLoading = false;
            }

            if (ReferenceEquals(Volatile.Read(ref _loadCts), loadCts))
            {
                Interlocked.CompareExchange(ref _loadCts, null, loadCts);
            }

            loadCts.Dispose();
            return;
        }

        try
        {
            if (!IsBoardLoadOwnerCurrent(owner) || loadVersion != Volatile.Read(ref _loadVersion) || (_hasLoaded && !force))
            {
                return;
            }

            var previousBoardId = CurrentBoard?.Board.ID;
            IsLoading = true;
            setLoading = true;
            StatusText = string.Empty;
            CloudRecovery = CloudRecoveryKind.None;

            if (_backendAvailabilityService.IsCloudMode)
            {
                var backend = await _backendAvailabilityService.CheckAsync(cancellationToken);
                VerifyOwner();
                if (!backend.IsAvailable)
                {
                    if (loadVersion == Volatile.Read(ref _loadVersion))
                    {
                        StatusText = CreateCloudUnavailableMessage(backend);
                        BoardList = [];
                        CurrentBoard = null;
                        _hasLoaded = true;
                    }

                    return;
                }
            }

            await _workspaceSelectionService.InitializeAsync();
            VerifyOwner();
            if (_backendAvailabilityService.IsCloudMode && _workspaceSelectionService.CurrentWorkspaceId is null)
            {
                if (loadVersion == Volatile.Read(ref _loadVersion))
                {
                    if (_workspaceSelectionService.IsSignInRequired)
                    {
                        CloudRecovery = CloudRecoveryKind.SignInRequired;
                        StatusText = string.Empty;
                    }
                    else if (_workspaceSelectionService.IsAccessEnded)
                    {
                        SetCloudAccessEnded(_workspaceSelectionService.StatusText);
                    }
                    else if (_workspaceSelectionService.IsEnvironmentAccessDenied)
                    {
                        SetEnvironmentAccessDenied();
                    }
                    else
                    {
                        StatusText = string.IsNullOrWhiteSpace(_workspaceSelectionService.StatusText)
                            ? $"Cloud workspace could not be selected. Sign in from {AccountLabel}, then try again."
                            : _workspaceSelectionService.StatusText;
                    }

                    BoardList = [];
                    CurrentBoard = null;
                    _hasLoaded = true;
                }

                return;
            }

            if (UsesBoardPaging)
            {
                await LoadInitialBoardPageAsync(owner, previousBoardId);
                VerifyOwner();
                _hasLoaded = true;
                return;
            }

            ClearBoardPaging();
            // Stale board loads are abandoned by version checks below. Do not cancel
            // in-flight cloud HTTP reads for ordinary navigation changes; that pushes
            // expected UI cancellation into the shared API transport pipeline.
            VerifyOwner();
            var boardDtos = await _boardReadService.GetBoardsAsync(CancellationToken.None,
                owner.Mode == WorkspaceDataMode.Cloud ? owner.Account : null, owner.Mode);
            VerifyOwner();

            if (loadVersion != Volatile.Read(ref _loadVersion))
            {
                return;
            }

            var boards = boardDtos
                .GroupBy(dto => dto.Id)
                .Select(group => CreateBoardViewModel(group.First()))
                .ToList();

            void Publish()
            {
                VerifyOwner();
                BoardList = new ObservableCollection<BoardViewModel>(boards);
                VerifyOwner();
                CurrentBoard = previousBoardId is int boardId
                    ? BoardList.FirstOrDefault(board => board.Board.ID == boardId) ?? BoardList.FirstOrDefault()
                    : BoardList.FirstOrDefault();
                VerifyOwner();
                _hasLoaded = true;
            }
            if (owner.Mode == WorkspaceDataMode.Cloud && owner.Account.AccountId is int accountId && _backendSession is not null)
                _backendSession.CommitAccountState(accountId, owner.Account.AuthenticationGeneration, Publish);
            else Publish();
        }
        catch (Exception) when (!IsBoardLoadOwnerCurrent(owner)) { }
        catch (OperationCanceledException) when (loadVersion != Volatile.Read(ref _loadVersion) || cancellationToken.IsCancellationRequested)
        {
        }
        catch (CloudSessionRefreshUnavailableException ex) when (_backendAvailabilityService.IsCloudMode)
        {
            if (loadVersion == Volatile.Read(ref _loadVersion))
            {
                CloudRecovery = CloudRecoveryKind.None;
                StatusText = $"Cloud workspace could not be loaded. {ex.Message}";
                BoardList = [];
                CurrentBoard = null;
                _hasLoaded = true;
            }
        }
        catch (CloudWorkspaceAccessRequiredException ex) when (_backendAvailabilityService.IsCloudMode)
        {
            if (loadVersion == Volatile.Read(ref _loadVersion))
            {
                SetCloudAccessEnded(ex.Message);
            }
        }
        catch (CloudEnvironmentAccessDeniedException) when (_backendAvailabilityService.IsCloudMode)
        {
            if (loadVersion == Volatile.Read(ref _loadVersion))
            {
                SetEnvironmentAccessDenied();
            }
        }
        catch (Exception ex) when (_backendAvailabilityService.IsCloudMode && IsAuthFailure(ex))
        {
            if (loadVersion == Volatile.Read(ref _loadVersion))
            {
                CloudRecovery = CloudRecoveryKind.SignInRequired;
                StatusText = string.Empty;
                BoardList = [];
                CurrentBoard = null;
                _hasLoaded = true;
            }
        }
        catch (Exception ex)
        {
            if (loadVersion == Volatile.Read(ref _loadVersion))
            {
                CloudRecovery = CloudRecoveryKind.None;
                StatusText = _backendAvailabilityService.IsCloudMode
                    ? "Cloud workspace could not be loaded. Check your connection and try again."
                    : $"Workspace could not be loaded. {ex.Message}";
                BoardList = [];
                CurrentBoard = null;
                _hasLoaded = true;
            }
        }
        finally
        {
            if (setLoading)
            {
                IsLoading = false;
            }

            if (lockTaken)
            {
                _loadLock.Release();
            }

            if (ReferenceEquals(Volatile.Read(ref _loadCts), loadCts))
            {
                Interlocked.CompareExchange(ref _loadCts, null, loadCts);
            }

            loadCts.Dispose();
        }
    }

    private async Task RetryLoadBoardsAsync()
    {
        var loadOwner = CaptureBoardLoadOwner();
        var generation = loadOwner.Account.AuthenticationGeneration;
        var account = loadOwner.Account;
        var mode = loadOwner.Mode;
        void Verify()
        {
            if (mode != _dataModeService.CurrentMode) throw new OperationCanceledException();
            if (_backendSession is not null && mode == WorkspaceDataMode.Cloud)
            {
                if (account.AccountId is not int id) throw new OperationCanceledException();
                _backendSession.CommitAccountState(id, generation, () => { });
            }
        }
        try
        {
            Verify();
            if (_cloudRecovery == CloudRecoveryKind.AccessEnded && _backendAvailabilityService.IsCloudMode)
            {
                var snapshot = await _billingService.RefreshCloudAsync(forceRefresh: true, account: account);
                Verify();
                if (snapshot.State == ClientBillingState.Unavailable)
                {
                    CloudRecovery = CloudRecoveryKind.None;
                    StatusText = string.IsNullOrWhiteSpace(snapshot.Message)
                        ? "Cloud billing could not be refreshed. Try again shortly."
                        : snapshot.Message;
                    return;
                }

                if (!snapshot.HasWorkspaceAccess)
                {
                    SetCloudAccessEnded(null);
                    return;
                }

                await _workspaceSelectionService.InitializeAsync(force: true);
                Verify();
            }

            CloudRecovery = CloudRecoveryKind.None;
            StatusText = string.Empty;
            _hasLoaded = false;
            await LoadBoardsAsync(force: true, loadOwner);
        }
        catch (Exception) when (!IsBoardLoadOwnerCurrent(loadOwner)) { }
        catch (OperationCanceledException) { }
        catch (CloudWorkspaceAccessRequiredException ex) when (_backendAvailabilityService.IsCloudMode)
        {
            SetCloudAccessEnded(ex.Message);
        }
        catch (KanbanApiException ex) when (_backendAvailabilityService.IsCloudMode && ex.StatusCode == System.Net.HttpStatusCode.PaymentRequired)
        {
            SetCloudAccessEnded(null);
        }
    }

    private void OpenAccountPlan() => _navigationService.NavigateTo(NavigationPageKeys.AccountPlanPage,
        _backendSession?.UsesServerSignIn == true ? AccountPlanSection.Account : AccountPlanSection.Plan);

    private async Task ContinueLocallyAsync()
    {
        if (!_dataModeService.IsCloudMode)
        {
            return;
        }

        CloudRecovery = CloudRecoveryKind.None;
        StatusText = string.Empty;
        BoardList = [];
        CurrentBoard = null;
        _hasLoaded = false;
        await _dataModeService.SetModeAsync(WorkspaceDataMode.Local);
        await LoadBoardsAsync(force: true);
    }

    public async Task<BoardViewModel?> NavigateToBoardAsync(KanbanTasker.Presentation.Models.BoardNavigationRequest request)
    {
        NavigationNotice = string.Empty;
        if (request.NotifyWhenTargetUnavailable && CurrentBoard != null)
        {
            CurrentBoard.IsPaneOpen = false;
        }
        if (!await TrySelectNavigationWorkspaceAsync(request)) return null;

        await RetryLoadBoardsAsync();
        if (HasLoadError || HasBlockingRecovery) return null;
        if (request.WorkspaceId is { } requestedWorkspaceId && _workspaceSelectionService.CurrentWorkspaceId != requestedWorkspaceId)
        {
            ShowUnavailableWorkspaceNotice(request);
            return null;
        }
        var board = BoardList.FirstOrDefault(item => item.Board.ID == request.BoardId);
        if (board is null && UsesBoardPaging)
        {
            board = await FindPagedBoardAsync(request.BoardId);
        }
        if (board != null)
        {
            CurrentBoard = board;
            if (request.TaskId is { } taskId)
            {
                board.RequestOpenTaskAfterLoad(taskId, request.NotifyWhenTargetUnavailable);
            }
        }
        else if (request.NotifyWhenTargetUnavailable)
        {
            NavigationNotice = "The board for this reminder is no longer available.";
        }

        return board;
    }

    private void ShowUnavailableWorkspaceNotice(BoardNavigationRequest request)
    {
        if (request.NotifyWhenTargetUnavailable)
        {
            NavigationNotice = "This task's workspace isn't available to this account or in the current workspace mode.";
        }
    }

    private async Task<bool> TrySelectNavigationWorkspaceAsync(BoardNavigationRequest request)
    {
        if (request.WorkspaceId is not { } workspaceId || _workspaceSelectionService.CurrentWorkspaceId == workspaceId)
        {
            return true;
        }

        await _workspaceSelectionService.InitializeAsync();
        var workspace = _workspaceSelectionService is IClientWorkspaceLookup lookup
            ? await lookup.FindWorkspaceAsync(workspaceId)
            : _workspaceSelectionService.Workspaces.FirstOrDefault(item => item.Id == workspaceId);
        if (workspace != null)
        {
            await _workspaceSelectionService.SelectWorkspaceAsync(workspace);
            if (_workspaceSelectionService.CurrentWorkspaceId == workspaceId) return true;
        }

        ShowUnavailableWorkspaceNotice(request);
        return false;
    }

    private async Task CreateBoardAsync()
    {
        var nextId = BoardList.Select(board => board.Board.ID).DefaultIfEmpty(0).Max() + 1;
        await CreateBoardAsync($"Board {nextId}", string.Empty);
    }

    public async Task<BoardViewModel?> CreateBoardAsync(string requestedName, string? requestedNotes)
    {
        BoardPages.CancelPendingRead();
        var input = BoardInputPolicy.Validate(requestedName, requestedNotes);
        if (!input.IsValid)
        {
            StatusText = input.ErrorMessage ?? "Board could not be created.";
            return null;
        }

        _pendingPlanLimit = null;

        var owner = CaptureBoardMutation();
        var dto = new BoardDto
        {
            WorkspaceId = owner.WorkspaceId,
            Name = input.Name,
            Notes = input.Description,
            Tasks = []
        };
        var result = await _boardMutations.SaveAsync(owner, dto);
        if (!owner.IsCurrent()) return null;
        if (result.Success)
        {
            var board = CreateBoardViewModel(result.Entity);
            BoardList.Add(board);
            CurrentBoard = board;
            OnPropertyChanged(nameof(IsBoardListEmpty));
            if (UsesBoardPaging) await RefreshBoardPagesAsync();
            return board;
        }

        if (string.Equals(result.ErrorCode, "max_boards", StringComparison.Ordinal))
        {
            _pendingPlanLimit = new PlanLimitRequest(
                "max_boards",
                "Board limit reached",
                result.ErrorMessage ?? "You have reached your board limit.");
            return null;
        }

        StatusText = string.IsNullOrWhiteSpace(result.ErrorMessage)
            ? "Board could not be created."
            : result.ErrorMessage;
        return null;
    }

    private string CreateCloudUnavailableMessage(BackendAvailabilitySnapshot backend)
    {
        return backend.State == BackendAvailabilityState.Misconfigured
            ? $"Kanban cloud is not configured correctly on this device. Check {AccountLabel}, then try again."
            : "Kanban cloud is unavailable right now. Check your connection and try again.";
    }

    private async Task DeleteSelectedBoardAsync()
    {
        var boardToDelete = CurrentBoard;
        if (boardToDelete == null)
        {
            return;
        }

        await DeleteBoardAsync(boardToDelete);
    }

    private async Task RenameSelectedBoardAsync()
    {
        if (CurrentBoard == null || string.IsNullOrWhiteSpace(BoardEditorName))
        {
            return;
        }

        await RenameBoardAsync(CurrentBoard, BoardEditorName);
    }

    public async Task<bool> RenameBoardAsync(BoardViewModel boardViewModel, string requestedName)
    {
        BoardPages.CancelPendingRead();
        var owner = CaptureBoardMutation();
        await boardViewModel.EnsureCompleteBoardAsync();
        if (!owner.IsCurrent()) return false;
        var board = boardViewModel.Board;
        var input = BoardInputPolicy.Validate(requestedName, board.Notes);
        if (!input.IsValid)
        {
            StatusText = input.ErrorMessage ?? "Board could not be renamed.";
            return false;
        }

        var newName = input.Name;
        if (board.Name.Equals(newName, StringComparison.Ordinal))
        {
            return true;
        }

        var dto = board.ToBoardDTO();
        dto.Name = newName;
        var result = await _boardMutations.SaveAsync(owner, dto);
        if (!owner.IsCurrent()) return false;
        if (!result.Success)
        {
            StatusText = result.ErrorMessage ?? "Board could not be renamed.";
            return false;
        }

        board.Name = result.Entity.Name;
        board.Notes = result.Entity.Notes;
        StatusText = string.Empty;
        if (CurrentBoard == boardViewModel)
        {
            BoardEditorName = board.Name;
        }

        OnPropertyChanged(nameof(BoardList));
        if (UsesBoardPaging) await RefreshBoardPagesAsync();
        return true;
    }

    public async Task<bool> UpdateBoardDetailsAsync(BoardViewModel boardViewModel, string requestedName, string requestedNotes)
    {
        BoardPages.CancelPendingRead();
        var owner = CaptureBoardMutation();
        await boardViewModel.EnsureCompleteBoardAsync();
        if (!owner.IsCurrent()) return false;
        var input = BoardInputPolicy.Validate(requestedName, requestedNotes);
        if (!input.IsValid)
        {
            StatusText = input.ErrorMessage ?? "Board could not be saved.";
            return false;
        }

        var board = boardViewModel.Board;
        var dto = board.ToBoardDTO();
        dto.Name = input.Name;
        dto.Notes = input.Description;
        var result = await _boardMutations.SaveAsync(owner, dto);
        if (!owner.IsCurrent()) return false;
        if (!result.Success)
        {
            StatusText = result.ErrorMessage ?? "Board could not be saved.";
            return false;
        }

        board.Name = result.Entity.Name;
        board.Notes = result.Entity.Notes;
        StatusText = string.Empty;
        if (CurrentBoard == boardViewModel)
        {
            BoardEditorName = board.Name;
        }

        OnPropertyChanged(nameof(BoardList));
        if (UsesBoardPaging) await RefreshBoardPagesAsync();
        return true;
    }

    public async Task DeleteBoardAsync(BoardViewModel boardViewModel)
    {
        BoardPages.CancelPendingRead();
        var owner = CaptureBoardMutation();
        var result = await _boardMutations.DeleteAsync(owner, boardViewModel.Board.ID);
        if (!owner.IsCurrent()) return;
        if (!result.Success)
        {
            StatusText = result.ErrorMessage ?? "The board could not be deleted.";
            return;
        }
        var deletedIndex = BoardList.IndexOf(boardViewModel);
        BoardList.Remove(boardViewModel);
        if (CurrentBoard == boardViewModel)
        {
            CurrentBoard = BoardList.ElementAtOrDefault(Math.Max(0, deletedIndex - 1));
        }

        OnPropertyChanged(nameof(IsBoardListEmpty));
        StatusText = string.Empty;
        if (UsesBoardPaging) await RefreshBoardPagesAsync();
    }

    private BoardViewModel CreateBoardViewModel(BoardDto dto)
    {
        var result = new BoardViewModel(new PresentationBoard(dto), _boardServices, _boardReadService, _taskServices, _tagServices, _listServices, _settings, _dataModeService, _apiClient, _recentTaskActivityContextStore, _localDataPathService, _checklistSessions);
        if (UsesBoardPaging && _workspaceSelectionService.CurrentWorkspaceId is int workspace)
            ConfigureBoardCloudPaging(result, CaptureBoardLoadOwner(), workspace);
        return result;
    }

    private static bool IsAuthFailure(Exception ex) =>
        ex is UnauthorizedAccessException
        || ex is KanbanApiException { StatusCode: System.Net.HttpStatusCode.Unauthorized };

    private void SetCloudAccessEnded(string? message)
    {
        CloudRecovery = CloudRecoveryKind.AccessEnded;
        StatusText = _backendSession?.UsesServerSignIn == true
            ? CloudAccessMessages.ServerAccessRestricted
            : string.IsNullOrWhiteSpace(message)
                ? "Cloud access has ended. Renew cloud access or move this device to local mode from Account & plan."
                : message;
        BoardList = [];
        CurrentBoard = null;
        _hasLoaded = true;
    }

    private void SetEnvironmentAccessDenied()
    {
        CloudRecovery = CloudRecoveryKind.EnvironmentAccessDenied;
        StatusText = CloudEnvironmentAccessDeniedException.SafeMessage;
        BoardList = [];
        CurrentBoard = null;
        _hasLoaded = true;
    }

    private enum CloudRecoveryKind
    {
        None,
        SignInRequired,
        AccessEnded,
        EnvironmentAccessDenied
    }
}
