using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardsViewModel
{
    private BoardLoadOwner? _boardPageOwner;
    private int? _boardPageWorkspace;
    private string _boardSearchText = string.Empty;
    private string? _boardPageQuery;
    private CancellationTokenSource? _boardQueryDelay;
    private readonly DiscoveryPageWindow _boardWindow = new();

    public event EventHandler? BoardWindowChanged;
    public event EventHandler? BoardWindowChanging;
    public long BoardViewportGeneration => _boardWindow.Generation;
    public long BoardWindowResetGeneration => _boardWindow.ResetGeneration;
    public void RememberVisibleBoard(int? id)
    {
        if (_boardPageOwner is { } owner && _boardPageWorkspace is int workspace && _boardPageQuery is { } query
            && IsBoardQueryCurrent(owner, workspace, query) && BoardPages.Items.Any(item => item.Id == id))
            _boardWindow.RememberVisible(id);
    }

    public ReversibleTaskWindowCollection<BoardSummaryDto> BoardPages { get; } = new(item => item.Id);
    public IAsyncRelayCommand LoadMoreBoardsCommand { get; private set; } = null!;
    public IAsyncRelayCommand LoadPreviousBoardsCommand { get; private set; } = null!;
    public IAsyncRelayCommand RefreshBoardPagesCommand { get; private set; } = null!;
    public IAsyncRelayCommand StartOfBoardsCommand { get; private set; } = null!;
    public bool UsesBoardPaging => _backendAvailabilityService.IsCloudMode
        && _backendSession is not null && _boardReadService is IClientBoardPageReader;
    public bool HasBoardCatalogAccessDenied => UsesBoardPaging && BoardPages.IsAccessDenied
        && BoardPages.ErrorStatusCode is System.Net.HttpStatusCode.Unauthorized
            or System.Net.HttpStatusCode.PaymentRequired or System.Net.HttpStatusCode.Forbidden;
    public string BoardResultSummary => BoardPages.TotalCount is long count
        ? $"{(BoardPages.IsAnchoredWindow ? "Window: showing" : "Showing")} {BoardPages.Items.Count:N0} of {count:N0} matching boards" : string.Empty;

    public string BoardSearchText
    {
        get => _boardSearchText;
        set
        {
            if (SetProperty(ref _boardSearchText, value ?? string.Empty) && UsesBoardPaging)
                _ = UiTask.ObserveAsync(QueueBoardQueryAsync());
        }
    }

    private void InitializeBoardPaging()
    {
        LoadMoreBoardsCommand = new AsyncRelayCommand(LoadMoreBoardsAsync, () => BoardPages.CanLoadMore);
        LoadPreviousBoardsCommand = new AsyncRelayCommand(LoadPreviousBoardsAsync, () => BoardPages.CanLoadPrevious);
        RefreshBoardPagesCommand = new AsyncRelayCommand(RefreshBoardPagesAsync, () => !BoardPages.IsLoading);
        StartOfBoardsCommand = new AsyncRelayCommand(async () =>
        {
            _boardWindow.Reset();
            await RefreshBoardPagesAsync();
        }, () => !BoardPages.IsLoading);
        BoardPages.PropertyChanged += (_, _) =>
        {
            LoadMoreBoardsCommand.NotifyCanExecuteChanged();
            LoadPreviousBoardsCommand.NotifyCanExecuteChanged();
            RefreshBoardPagesCommand.NotifyCanExecuteChanged();
            StartOfBoardsCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(BoardResultSummary));
            OnPropertyChanged(nameof(HasBoardCatalogAccessDenied));
        };
    }

    private void BoardSessionChanged(object? sender, BackendSessionChangedEventArgs args)
    {
        if (_boardPageOwner is null || IsBoardLoadOwnerCurrent(_boardPageOwner)) return;
        ClearBoardPaging();
        BoardList.Clear();
        CurrentBoard = null;
        _hasLoaded = false;
        OnPropertyChanged(nameof(IsBoardListEmpty));
    }

    private bool IsBoardQueryCurrent(BoardLoadOwner owner, int workspace, string query) =>
        UsesBoardPaging && IsBoardLoadOwnerCurrent(owner)
        && _workspaceSelectionService.CurrentWorkspaceId == workspace && BoardSearchText.Trim() == query;

    private void ResetBoardQuery(BoardLoadOwner owner, int workspace)
    {
        if (_boardPageOwner != owner || _boardPageWorkspace != workspace || _boardPageQuery != BoardSearchText.Trim())
            _boardWindow.Reset();
        _boardPageOwner = owner;
        _boardPageWorkspace = workspace;
        _boardPageQuery = BoardSearchText.Trim();
        var query = _boardPageQuery;
        BoardPages.Reset((window, token) => ((IClientBoardPageReader)_boardReadService).ReadBoardsPageAsync(
            workspace, new PageRequest { Cursor = window.Cursor, PageSize = ReversibleTaskWindowCollection<BoardSummaryDto>.PageSize },
            new DiscoveryPageFilters { Query = query, Archive = "all" }, token, owner.Account, window.AnchorTaskId, window.BeforeTaskId),
            () => IsBoardQueryCurrent(owner, workspace, query),
            () => new TaskWindowBookmark(_boardWindow.VisibleId, new HashSet<int>()));
        OnPropertyChanged(nameof(UsesBoardPaging));
    }

    private void ClearBoardPaging()
    {
        _boardQueryDelay?.Cancel();
        BoardPages.Clear();
        _boardPageOwner = null;
        _boardPageWorkspace = null;
        _boardPageQuery = null;
        _boardWindow.Reset();
        OnPropertyChanged(nameof(UsesBoardPaging));
    }

    private async Task LoadInitialBoardPageAsync(BoardLoadOwner owner, int? previousBoardId)
    {
        if (_workspaceSelectionService.CurrentWorkspaceId is not int workspace) return;
        if (_boardPageOwner != owner || _boardPageWorkspace != workspace)
        {
            BoardList.Clear();
            CurrentBoard = null;
        }
        ResetBoardQuery(owner, workspace);
        await BoardPages.LoadMoreAsync();
        PublishBoardPages();
        if (!IsBoardQueryCurrent(owner, workspace, _boardPageQuery!)) return;
        if (previousBoardId is int id && CurrentBoard is null) CurrentBoard = await FindPagedBoardAsync(id);
        CurrentBoard ??= BoardList.FirstOrDefault();
    }

    private async Task LoadMoreBoardsAsync()
    {
        await BoardPages.LoadMoreAsync();
        await BoardPages.RecoverChangedWindowAsync();
        PublishBoardPages();
    }

    private async Task RefreshBoardPagesAsync()
    {
        await BoardPages.RefreshFromAsync(_boardWindow.VisibleId);
        PublishBoardPages();
    }

    private async Task LoadPreviousBoardsAsync()
    {
        await BoardPages.LoadPreviousAsync();
        await BoardPages.RecoverChangedWindowAsync();
        PublishBoardPages();
    }

    private async Task QueueBoardQueryAsync()
    {
        if (_workspaceSelectionService.CurrentWorkspaceId is not int workspace) return;
        var delay = new CancellationTokenSource();
        Interlocked.Exchange(ref _boardQueryDelay, delay)?.Cancel();
        ResetBoardQuery(CaptureBoardLoadOwner(), workspace);
        try
        {
            await Task.Delay(250, delay.Token);
            if (!delay.IsCancellationRequested && ReferenceEquals(_boardQueryDelay, delay))
                await LoadMoreBoardsAsync();
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested) { }
        finally
        {
            Interlocked.CompareExchange(ref _boardQueryDelay, null, delay);
            delay.Dispose();
        }
    }

    private void PublishBoardPages()
    {
        if (_boardPageOwner is not { } owner || _boardPageWorkspace is not int workspace
            || _boardPageQuery is not { } query || !IsBoardQueryCurrent(owner, workspace, query)) return;
        try
        {
            CommitBoardOwner(owner, workspace, () => ReconcileBoardRows(owner, workspace));
        }
        catch (OperationCanceledException) when (!IsBoardQueryCurrent(owner, workspace, query))
        {
            ClearBoardPaging();
            BoardList.Clear();
            CurrentBoard = null;
        }
    }

    private void ReconcileBoardRows(BoardLoadOwner owner, int workspace)
    {
        BoardWindowChanging?.Invoke(this, EventArgs.Empty);
        var desired = BoardPages.Items.Select(summary =>
            BoardList.FirstOrDefault(existing => existing.Board.ID == summary.Id)
            ?? (CurrentBoard is { } current && current.Board.ID == summary.Id ? current : null)
            ?? CreateSummaryBoard(summary, owner, workspace)).ToList();
        for (var index = 0; index < desired.Count; index++)
        {
            var oldIndex = BoardList.IndexOf(desired[index]);
            if (oldIndex < 0) BoardList.Insert(index, desired[index]);
            else if (oldIndex != index) BoardList.Move(oldIndex, index);
        }
        while (BoardList.Count > desired.Count) BoardList.RemoveAt(BoardList.Count - 1);
        if (HasBoardCatalogAccessDenied)
            CurrentBoard = null;
        OnPropertyChanged(nameof(IsBoardListEmpty));
        OnPropertyChanged(nameof(BoardResultSummary));
        _boardWindow.Publish(BoardPages.CollectionVersion, BoardPages.Items.FirstOrDefault()?.Id);
        BoardWindowChanged?.Invoke(this, EventArgs.Empty);
    }

    private BoardViewModel CreateSummaryBoard(BoardSummaryDto summary, BoardLoadOwner owner, int workspace)
    {
        var viewModel = new BoardViewModel(new PresentationBoard(summary), _boardServices, _boardReadService,
            _taskServices, _tagServices, _listServices, _settings, _dataModeService, _apiClient,
            _recentTaskActivityContextStore, _localDataPathService, _checklistSessions);
        viewModel.ConfigureSummaryDetails(async token => ToBoardDetails(
            await ((IClientBoardPageReader)_boardReadService).ReadBoardMetadataAsync(workspace, summary.Id, token, owner.Account)),
            action => CommitBoardOwner(owner, workspace, action));
        ConfigureBoardCloudPaging(viewModel, owner, workspace);
        return viewModel;
    }

    private void ConfigureBoardCloudPaging(BoardViewModel board, BoardLoadOwner owner, int workspace) =>
        board.ConfigureCloudPaging((IClientBoardPageReader)_boardReadService, workspace, owner.Account,
            () => IsBoardLoadOwnerCurrent(owner) && _workspaceSelectionService.CurrentWorkspaceId == workspace,
            action => CommitBoardOwner(owner, workspace, action));

    private void CommitBoardOwner(BoardLoadOwner owner, int workspace, Action action)
    {
        if (!IsBoardLoadOwnerCurrent(owner) || _workspaceSelectionService.CurrentWorkspaceId != workspace)
            throw new OperationCanceledException("The board owner changed.");
        if (owner.Account.AccountId is not int accountId) throw new OperationCanceledException();
        _backendSession!.CommitAccountState(accountId, owner.Account.AuthenticationGeneration, action);
    }

    private async Task<BoardViewModel?> FindPagedBoardAsync(int id)
    {
        if (_workspaceSelectionService.CurrentWorkspaceId is not int workspace) return null;
        var owner = CaptureBoardLoadOwner();
        try
        {
            var metadata = await ((IClientBoardPageReader)_boardReadService).ReadBoardMetadataAsync(
                workspace, id, CancellationToken.None, owner.Account);
            BoardViewModel? result = null;
            CommitBoardOwner(owner, workspace, () => result = CreateBoardViewModel(ToBoardDetails(metadata)));
            return result;
        }
        catch (KanbanTasker.Api.Client.KanbanApiException exception)
            when (exception.StatusCode == System.Net.HttpStatusCode.NotFound) { return null; }
    }

    private static BoardDto ToBoardDetails(BoardMetadataDto metadata) => new()
    {
        Id = metadata.Id, WorkspaceId = metadata.WorkspaceId, Name = metadata.Name,
        Notes = metadata.Notes, CreatedAt = metadata.CreatedAt, ArchivedAt = metadata.ArchivedAt
    };
}
