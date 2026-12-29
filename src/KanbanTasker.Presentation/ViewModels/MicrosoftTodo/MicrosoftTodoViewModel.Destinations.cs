using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class MicrosoftTodoViewModel
{
    private long _destinationGeneration;
    private long _boardGeneration;
    private long _columnGeneration;
    private bool _usesDestinationPaging;
    private WorkspaceDto? _destinationWorkspace;
    private BoardDto? _destinationBoard;
    private string _workspaceSearch = string.Empty;
    private string _boardSearch = string.Empty;
    private string _columnSearch = string.Empty;
    private string _destinationError = string.Empty;
    private string? _workspaceQuery;
    private string? _boardQuery;
    private int? _boardWorkspaceId;
    private readonly DiscoveryPageWindow _workspaceWindow = new();
    private readonly DiscoveryPageWindow _boardWindow = new();

    public ReversibleTaskWindowCollection<WorkspaceDto> WorkspacePages { get; } = new(row => row.Id);
    public ReversibleTaskWindowCollection<BoardSummaryDto> BoardPages { get; } = new(row => row.Id);
    public ConfiguredColumnPicker DestinationColumns { get; } = new();
    public bool UsesDestinationPaging
    {
        get => _usesDestinationPaging;
        private set => SetProperty(ref _usesDestinationPaging, value);
    }
    public string WorkspaceSearch
    {
        get => _workspaceSearch;
        set => SetProperty(ref _workspaceSearch, value);
    }
    public string BoardSearch
    {
        get => _boardSearch;
        set => SetProperty(ref _boardSearch, value);
    }
    public string ColumnSearch
    {
        get => _columnSearch;
        set => SetProperty(ref _columnSearch, value);
    }
    public string DestinationError
    {
        get => _destinationError;
        private set => SetProperty(ref _destinationError, value);
    }
    public IAsyncRelayCommand MoreWorkspacesCommand { get; private set; } = null!;
    public IAsyncRelayCommand MoreBoardsCommand { get; private set; } = null!;
    public IAsyncRelayCommand PreviousWorkspacesCommand { get; private set; } = null!;
    public IAsyncRelayCommand PreviousBoardsCommand { get; private set; } = null!;
    public IAsyncRelayCommand MoreColumnsCommand { get; private set; } = null!;
    public IAsyncRelayCommand SearchWorkspacesCommand { get; private set; } = null!;
    public IAsyncRelayCommand SearchBoardsCommand { get; private set; } = null!;
    public IAsyncRelayCommand SearchColumnsCommand { get; private set; } = null!;
    public event EventHandler? DestinationWorkspaceWindowChanged;
    public event EventHandler? DestinationBoardWindowChanged;
    public int? VisibleDestinationWorkspaceId => _workspaceWindow.VisibleId;
    public int? VisibleDestinationBoardId => _boardWindow.VisibleId;
    public long DestinationWorkspaceGeneration => _destinationGeneration;
    public long DestinationBoardGeneration => _boardGeneration;
    public bool DestinationDiscoveryReady => !WorkspacePages.RequiresRefresh && !BoardPages.RequiresRefresh
        && !WorkspacePages.IsAccessDenied && !BoardPages.IsAccessDenied;
    public bool OwnsDestinationWorkspaceWindow(long generation) => _importContext is { } owner
        && OwnsDestinations(owner, generation) && !WorkspacePages.IsAccessDenied;
    public bool OwnsDestinationBoardWindow(long generation) => generation == _boardGeneration
        && OwnsDestinationWorkspaceWindow(_destinationGeneration) && !BoardPages.IsAccessDenied;
    public void RememberDestinationWorkspace(int id)
    {
        if (WorkspacePages.Items.Any(row => row.Id == id))
            _workspaceWindow.RememberVisible(id);
    }
    public void RememberDestinationBoard(int id)
    {
        if (BoardPages.Items.Any(row => row.Id == id))
            _boardWindow.RememberVisible(id);
    }

    private void InitializeDestinationPaging()
    {
        MoreWorkspacesCommand = new AsyncRelayCommand(MoreDestinationWorkspacesAsync, () => WorkspacePages.CanLoadMore);
        MoreBoardsCommand = new AsyncRelayCommand(MoreDestinationBoardsAsync, () => BoardPages.CanLoadMore);
        PreviousWorkspacesCommand = new AsyncRelayCommand(() => ShiftDestinationWorkspacesAsync(true), () => WorkspacePages.CanLoadPrevious);
        PreviousBoardsCommand = new AsyncRelayCommand(() => ShiftDestinationBoardsAsync(true), () => BoardPages.CanLoadPrevious);
        MoreColumnsCommand = new AsyncRelayCommand(MoreDestinationColumnsAsync, () => DestinationColumns.CanLoadMore);
        SearchWorkspacesCommand = new AsyncRelayCommand(LoadDestinationWorkspacesAsync);
        SearchBoardsCommand = new AsyncRelayCommand(() => LoadDestinationBoardsAsync(_destinationWorkspace, BoardSearch));
        SearchColumnsCommand = new AsyncRelayCommand(() => LoadDestinationColumnsAsync(_destinationWorkspace, _destinationBoard, ColumnSearch));
        WorkspacePages.StateChanged += (_, _) =>
        {
            MoreWorkspacesCommand.NotifyCanExecuteChanged();
            PreviousWorkspacesCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(DestinationDiscoveryReady));
        };
        BoardPages.StateChanged += (_, _) =>
        {
            MoreBoardsCommand.NotifyCanExecuteChanged();
            PreviousBoardsCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(DestinationDiscoveryReady));
        };
        DestinationColumns.PropertyChanged += (_, _) =>
        {
            MoreColumnsCommand.NotifyCanExecuteChanged();
            if (DestinationColumns.IsAccessDenied) ColumnOptions.Clear();
        };
        DestinationColumns.WindowChanged += (_, _) => PublishDestinationColumns();
    }

    public void CancelDestinationReads()
    {
        ClearDestinationPages();
    }

    private bool OwnsDestinations(MicrosoftTodoImportContext owner, long generation)
    {
        if (_importContext != owner || _destinationGeneration != generation) return false;
        try
        {
            _todoSyncService.CommitImportState(owner, () => { });
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private void ClearDestinationPages()
    {
        _destinationGeneration++;
        ClearDestinationBoards();
        WorkspacePages.Clear();
        Workspaces.Clear();
        _workspaceWindow.Reset();
        _workspaceQuery = null;
        _destinationWorkspace = null;
        OnPropertyChanged(nameof(DefaultWorkspace));
    }

    private void ClearDestinationBoards()
    {
        _boardGeneration++;
        _columnGeneration++;
        BoardPages.Clear();
        _boardWindow.Reset();
        _boardQuery = null;
        _boardWorkspaceId = null;
        DestinationColumns.Clear();
        Boards.Clear();
        ColumnOptions.Clear();
        _destinationBoard = null;
        OnPropertyChanged(nameof(DefaultBoard));
    }

    private async Task LoadDestinationWorkspacesAsync()
    {
        if (!UsesDestinationPaging || _importContext is not { } owner || _todoSyncService is not IClientTodoDestinationReader reader) return;
        var preferredId = _destinationWorkspace?.Id ?? _workspaceSelectionService.CurrentWorkspaceId ?? _settings.Get("MicrosoftTodoDefaultWorkspaceId", 0);
        var previousWorkspaceId = _destinationWorkspace?.Id;
        var previousBoardId = _destinationBoard?.Id;
        var query = WorkspaceSearch.Trim();
        var sameQuery = _workspaceQuery == query && WorkspacePages.CollectionVersion is not null;
        _destinationGeneration++;
        DestinationError = string.Empty;
        var generation = _destinationGeneration;
        _workspaceQuery = query;
        Task<PageDto<WorkspaceDto>> Read(TaskWindowRead window, CancellationToken token) => reader.ReadWorkspacesAsync(query,
            new() { PageSize = 50, Cursor = window.Cursor }, owner, token, window.AnchorTaskId, window.BeforeTaskId);
        TaskWindowBookmark Bookmark() => new(_workspaceWindow.VisibleId, new HashSet<int>());
        bool Current() => OwnsDestinations(owner, generation) && query == WorkspaceSearch.Trim();
        if (sameQuery) WorkspacePages.Rebind(Read, Current, Bookmark);
        else
        {
            _workspaceWindow.Reset();
            Workspaces.Clear();
            WorkspacePages.Reset(Read, Current, Bookmark);
        }
        try
        {
            var selected = preferredId > 0 ? await reader.ReadWorkspaceAsync(preferredId, owner) : null;
            if (!Current())
            {
                RetireLostDestinationOwner(owner);
                return;
            }
            if (selected is not null && selected.Id != preferredId) throw new InvalidOperationException("The selected workspace metadata did not match.");
            if (selected?.Id != previousWorkspaceId) ClearDestinationBoards();
            _destinationWorkspace = selected?.ArchivedAt is null ? selected : null;
            if (sameQuery)
            {
                await WorkspacePages.RefreshFromAsync(_workspaceWindow.VisibleId);
                if (!Current())
                {
                    RetireLostDestinationOwner(owner);
                    return;
                }
                PublishDestinationWorkspaces();
            }
            else await MoreDestinationWorkspacesAsync();
            if (!Current() || WorkspacePages.HasError) return;
            _destinationWorkspace ??= Workspaces.FirstOrDefault();
            OnPropertyChanged(nameof(DefaultWorkspace));
            await LoadDestinationBoardsAsync(_destinationWorkspace, preferredBoardId:
                _destinationWorkspace?.Id == previousWorkspaceId ? previousBoardId : null);
        }
        catch (OperationCanceledException)
        {
            RetireLostDestinationOwner(owner);
        }
        catch (Exception failure)
        {
            if (!Current())
            {
                RetireLostDestinationOwner(owner);
                return;
            }
            if (IsDestinationDenial(failure)) ClearDestinationPages();
            DestinationError = "Kanban workspaces could not load. Refresh the destinations to retry.";
        }
    }

    private Task MoreDestinationWorkspacesAsync() => ShiftDestinationWorkspacesAsync(false);

    private async Task ShiftDestinationWorkspacesAsync(bool previous)
    {
        if (_importContext is not { } owner) return;
        var generation = _destinationGeneration;
        if (previous)
            await WorkspacePages.LoadPreviousAsync();
        else
            await WorkspacePages.LoadMoreAsync();
        if (!OwnsDestinations(owner, generation))
        {
            RetireLostDestinationOwner(owner);
            return;
        }
        if (WorkspacePages.RequiresRefresh && WorkspacePages.ErrorStatusCode == System.Net.HttpStatusCode.Conflict)
        {
            await WorkspacePages.RecoverChangedWindowAsync();
            if (WorkspacePages.RequiresRefresh) DestinationError = "The workspace results changed. Refresh the destinations before importing.";
        }
        if (!OwnsDestinations(owner, generation))
        {
            RetireLostDestinationOwner(owner);
            return;
        }
        PublishDestinationWorkspaces();
    }

    private void PublishDestinationWorkspaces()
    {
        if (WorkspacePages.IsAccessDenied)
        {
            _destinationWorkspace = null;
            Workspaces.Clear();
            ClearDestinationBoards();
            OnPropertyChanged(nameof(DefaultWorkspace));
            return;
        }
        ReplaceCollection(Workspaces, WorkspacePages.Items, row => row.Id);
        _workspaceWindow.Publish(WorkspacePages.CollectionVersion, WorkspacePages.Items.FirstOrDefault()?.Id);
        DestinationWorkspaceWindowChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task LoadDestinationBoardsAsync(WorkspaceDto? workspace, string query = "", int? preferredBoardId = null)
    {
        if (_importContext is not { } owner || _todoSyncService is not IClientTodoDestinationReader reader || !UsesDestinationPaging) return;
        if (workspace is not null && workspace.Id != _destinationWorkspace?.Id && !Workspaces.Any(row => row.Id == workspace.Id)) return;
        var preferredId = preferredBoardId ?? (_destinationWorkspace?.Id == workspace?.Id ? _destinationBoard?.Id : null);
        preferredId ??= _settings.Get("MicrosoftTodoDefaultBoardId", 0);
        query = query.Trim();
        var sameQuery = workspace is not null && _boardWorkspaceId == workspace.Id && _boardQuery == query && BoardPages.CollectionVersion is not null;
        if (sameQuery)
        {
            _boardGeneration++;
            _columnGeneration++;
        }
        else ClearDestinationBoards();
        _destinationWorkspace = workspace;
        OnPropertyChanged(nameof(DefaultWorkspace));
        BoardSearch = query;
        if (workspace is null) return;
        var generation = _destinationGeneration;
        var boardGeneration = _boardGeneration;
        _boardQuery = query;
        _boardWorkspaceId = workspace.Id;
        bool Current() => OwnsDestinations(owner, generation) && boardGeneration == _boardGeneration && query == BoardSearch.Trim();
        async Task<PageDto<BoardSummaryDto>> Read(TaskWindowRead window, CancellationToken token)
        {
            var page = await reader.ReadBoardsAsync(workspace.Id, query, new() { PageSize = 50, Cursor = window.Cursor },
                owner, token, window.AnchorTaskId, window.BeforeTaskId);
            if (page.Items.Any(row => row.WorkspaceId != workspace.Id || row.ArchivedAt is not null))
                throw new InvalidOperationException("The board choices did not match the selected workspace.");
            return page;
        }
        TaskWindowBookmark Bookmark() => new(_boardWindow.VisibleId, new HashSet<int>());
        if (sameQuery) BoardPages.Rebind(Read, Current, Bookmark);
        else BoardPages.Reset(Read, Current, Bookmark);
        try
        {
            var selected = preferredId > 0 ? await reader.ReadBoardAsync(workspace.Id, preferredId.Value, owner) : null;
            if (!Current())
            {
                RetireLostDestinationOwner(owner);
                return;
            }
            if (selected is not null && (selected.Id != preferredId || selected.WorkspaceId != workspace.Id))
                throw new InvalidOperationException("The selected board metadata did not match.");
            _destinationBoard = selected is { ArchivedAt: null } && selected.WorkspaceId == workspace.Id
                ? new() { Id = selected.Id, WorkspaceId = selected.WorkspaceId, Name = selected.Name } : null;
            if (sameQuery)
            {
                await BoardPages.RefreshFromAsync(_boardWindow.VisibleId);
                if (!Current())
                {
                    RetireLostDestinationOwner(owner);
                    return;
                }
                PublishDestinationBoards();
            }
            else await MoreDestinationBoardsAsync();
            if (!Current() || BoardPages.HasError) return;
            _destinationBoard ??= Boards.FirstOrDefault();
            OnPropertyChanged(nameof(DefaultBoard));
            await LoadDestinationColumnsAsync(workspace, _destinationBoard);
        }
        catch (OperationCanceledException)
        {
            RetireLostDestinationOwner(owner);
        }
        catch (Exception failure)
        {
            if (!Current())
            {
                RetireLostDestinationOwner(owner);
                return;
            }
            if (IsDestinationDenial(failure)) ClearDestinationBoards();
            DestinationError = "Kanban boards could not load. Refresh the destinations to retry.";
        }
    }

    private Task MoreDestinationBoardsAsync() => ShiftDestinationBoardsAsync(false);

    private async Task ShiftDestinationBoardsAsync(bool previous)
    {
        if (_importContext is not { } owner) return;
        var generation = _destinationGeneration;
        var boardGeneration = _boardGeneration;
        if (previous)
            await BoardPages.LoadPreviousAsync();
        else
            await BoardPages.LoadMoreAsync();
        if (!OwnsDestinations(owner, generation) || boardGeneration != _boardGeneration)
        {
            RetireLostDestinationOwner(owner);
            return;
        }
        if (BoardPages.RequiresRefresh && BoardPages.ErrorStatusCode == System.Net.HttpStatusCode.Conflict)
        {
            await BoardPages.RecoverChangedWindowAsync();
            if (BoardPages.RequiresRefresh) DestinationError = "The board results changed. Refresh the destinations before importing.";
        }
        if (!OwnsDestinations(owner, generation) || boardGeneration != _boardGeneration)
        {
            RetireLostDestinationOwner(owner);
            return;
        }
        PublishDestinationBoards();
    }

    private void PublishDestinationBoards()
    {
        if (BoardPages.IsAccessDenied)
        {
            DestinationError = BoardPages.Error;
            ClearDestinationBoards();
            return;
        }
        // These are destination choices only; no editable board save consumes them.
        var rows = BoardPages.Items.Select(row => new BoardDto { Id = row.Id, WorkspaceId = row.WorkspaceId, Name = row.Name }).ToList();
        ReplaceCollection(Boards, rows, row => row.Id);
        _boardWindow.Publish(BoardPages.CollectionVersion, BoardPages.Items.FirstOrDefault()?.Id);
        DestinationBoardWindowChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task LoadDestinationColumnsAsync(WorkspaceDto? workspace, BoardDto? board, string query = "")
    {
        if (_importContext is not { } owner || _todoSyncService is not IClientTodoDestinationReader reader || !UsesDestinationPaging) return;
        if (workspace is not null && workspace.Id != _destinationWorkspace?.Id || board is not null &&
            (board.WorkspaceId != workspace?.Id || board.Id != _destinationBoard?.Id && !Boards.Any(row => row.Id == board.Id))) return;
        var selected = _destinationBoard?.Id == board?.Id ? DestinationColumns.SelectedName : null;
        var generation = _destinationGeneration;
        var columnGeneration = ++_columnGeneration;
        _destinationBoard = board;
        OnPropertyChanged(nameof(DefaultBoard));
        ColumnSearch = query;
        if (workspace is null || board is null || owner.Account is null)
        {
            DestinationColumns.Clear();
            ColumnOptions.Clear();
            return;
        }
        bool Current() => OwnsDestinations(owner, generation) && columnGeneration == _columnGeneration;
        await DestinationColumns.ResetBoundedAsync(new(workspace.Id, board.Id, owner.Account), query.Trim(),
            selected ?? (string.IsNullOrEmpty(DefaultColumn) ? null : DefaultColumn),
            (filter, page, token) => reader.ReadColumnsAsync(workspace.Id, board.Id, filter,
                new() { PageSize = 50, Cursor = page.Cursor }, owner, token, page.AnchorTaskId, page.BeforeTaskId),
            (name, token) => reader.ReadColumnSelectionAsync(workspace.Id, board.Id, name, owner, token), Current,
            (id, token) => reader.ReadColumnAsync(workspace.Id, board.Id, id, owner, token));
        if (Current()) PublishDestinationColumns();
    }

    private async Task MoreDestinationColumnsAsync()
    {
        if (_importContext is not { } owner) return;
        var generation = _destinationGeneration;
        var columnGeneration = _columnGeneration;
        await DestinationColumns.LoadMoreAsync();
        if (OwnsDestinations(owner, generation) && columnGeneration == _columnGeneration) PublishDestinationColumns();
    }

    private void PublishDestinationColumns()
    {
        if (DestinationColumns.IsAccessDenied)
        {
            ColumnOptions.Clear();
            return;
        }
        ReplaceCollection(ColumnOptions, DestinationColumns.Names, name => name, StringComparer.Ordinal);
    }

    private bool ValidateDestination(MicrosoftTodoAddOptions options)
    {
        if (!UsesDestinationPaging) return true;
        if (options.WorkspaceId == _destinationWorkspace?.Id && options.BoardId == _destinationBoard?.Id &&
            DestinationDiscoveryReady &&
            DestinationColumns.CanUseSelection(options.ColumnName)) return true;
        DestinationError = "Choose an available workspace, board and column before importing.";
        return false;
    }

    private Task<RowOpResult<TaskDto>> CopyToDestinationAsync(MicrosoftTodoTaskCacheDto task,
        MicrosoftTodoAddOptions options, MicrosoftTodoImportContext owner) => !UsesDestinationPaging
        ? _todoSyncService.CopyToKanbanAsync(task, options, owner)
        : DestinationWriter().CopyToOwnedDestinationAsync(task, options, owner, CaptureDestinationAdmission(options, owner));

    private Task<MicrosoftTodoBulkResultDto> AddToDestinationAsync(IReadOnlyList<MicrosoftTodoTaskCacheDto> tasks,
        MicrosoftTodoAddOptions options, MicrosoftTodoImportContext owner) => !UsesDestinationPaging
        ? _todoSyncService.AddToKanbanAsync(tasks, options, owner)
        : DestinationWriter().AddToOwnedDestinationAsync(tasks, options, owner, CaptureDestinationAdmission(options, owner));

    private IClientTodoDestinationWriter DestinationWriter() => _todoSyncService as IClientTodoDestinationWriter
        ?? throw new OperationCanceledException("Cloud import destination admission is unavailable.");

    private Action CaptureDestinationAdmission(MicrosoftTodoAddOptions options, MicrosoftTodoImportContext owner)
    {
        var proof = DestinationColumns.CaptureSelection(options.ColumnName)
            ?? throw new OperationCanceledException("The selected column is no longer available.");
        var generation = _destinationGeneration;
        var boardGeneration = _boardGeneration;
        var columnGeneration = _columnGeneration;
        var workspaceId = options.WorkspaceId;
        var boardId = options.BoardId;
        var name = options.ColumnName;
        return () =>
        {
            if (!OwnsDestinations(owner, generation) || boardGeneration != _boardGeneration || columnGeneration != _columnGeneration ||
                !DestinationDiscoveryReady ||
                _destinationWorkspace?.Id != workspaceId || _destinationBoard?.Id != boardId ||
                options.WorkspaceId != workspaceId || options.BoardId != boardId || options.ColumnName != name ||
                !DestinationColumns.IsSelectionCurrent(proof))
                throw new OperationCanceledException("The import destination changed before submission.");
        };
    }

    private static bool IsDestinationDenial(Exception failure) => failure is KanbanTasker.Api.Client.KanbanApiException
        { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.PaymentRequired
            or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.NotFound };

    private void RetireLostDestinationOwner(MicrosoftTodoImportContext owner)
    {
        if (_importContext == owner && !OwnsDestinations(owner, _destinationGeneration))
            ClearDestinationPages();
    }
}
