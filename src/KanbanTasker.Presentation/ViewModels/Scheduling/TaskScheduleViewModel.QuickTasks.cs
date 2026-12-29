using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Models;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Api.Client;
using System.Net;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class TaskScheduleViewModel
{
    private long _quickBoardQueryGeneration;
    private long _quickBoardSelectionIntent;
    private string _quickBoardQuery = string.Empty;
    private int? _quickBoardAnchor;
    private AgendaOwner? _quickBoardOwner;
    private AgendaBoardSummaryDto? _selectedQuickBoard;
    private string? _selectedQuickBoardVersion;
    private CancellationTokenSource? _quickBoardSelectionRequest;
    private DateTimeOffset? _quickBoardRetryAt;
    private bool _quickBoardProofLoading;
    private string _quickBoardSelectionError = string.Empty;
    internal Func<DateTimeOffset> QuickBoardClock { get; set; } = () => DateTimeOffset.UtcNow;

    public AgendaBoardSummaryDto? SelectedQuickBoard => _selectedQuickBoard;
    public int? VisibleQuickBoardId => _quickBoardAnchor;
    public long QuickBoardWindowGeneration => _quickBoardQueryGeneration;
    public string QuickBoardError => string.IsNullOrEmpty(_quickBoardSelectionError)
        ? QuickBoardPages.Error : _quickBoardSelectionError;
    public bool CanUseQuickBoard => _quickBoardOwner is { } owner && IsCurrent(owner)
        && !_quickBoardProofLoading && !QuickBoardPages.IsLoading && !QuickBoardPages.RequiresRefresh
        && !QuickBoardPages.HasError && string.IsNullOrEmpty(_quickBoardSelectionError)
        && _selectedQuickBoard is { ArchivedAt: null } && _selectedQuickBoardVersion is not null
        && _selectedQuickBoardVersion == QuickBoardPages.CollectionVersion;
    private bool CanReadQuickBoards => !_quickBoardProofLoading
        && (_quickBoardRetryAt is null || QuickBoardClock() >= _quickBoardRetryAt);
    public event EventHandler? QuickBoardWindowChanged;

    public bool OwnsQuickBoardWindow(long generation) => generation == _quickBoardQueryGeneration
        && _quickBoardOwner is { } owner && IsCurrent(owner);

    public void CaptureQuickBoardAnchor(int id)
    {
        if (OwnsQuickBoardWindow(_quickBoardQueryGeneration) && QuickBoardPages.Items.Any(row => row.Id == id))
            _quickBoardAnchor = id;
    }

    public async Task RefreshQuickBoardsAsync(string query = "")
    {
        if (!UsesAgendaPaging)
        {
            QuickBoards.Clear();
            foreach (var board in Boards.Where(board => board.Name.Contains(query, StringComparison.OrdinalIgnoreCase)))
                QuickBoards.Add(new(board.Id, board.WorkspaceId ?? 0, string.Empty, board.Name, string.Empty,
                    board.CreatedAt, board.ArchivedAt, board.Tasks.Count));
            return;
        }
        if (_agendaOwner is not { } owner || !IsCurrent(owner)) return;
        if (_quickBoardRetryAt is { } retryAt && QuickBoardClock() < retryAt) return;
        var sameOwner = _quickBoardOwner?.Account == owner.Account && _quickBoardOwner.WorkspaceId == owner.WorkspaceId;
        var sameQuery = sameOwner && _quickBoardQuery == query.Trim()
            && !QuickBoardPages.IsAccessDenied;
        if (!sameOwner) CancelQuickBoardReads();
        _quickBoardSelectionIntent++;
        _quickBoardSelectionRequest?.Cancel();
        _quickBoardSelectionRequest?.Dispose();
        _quickBoardSelectionRequest = null;
        _quickBoardProofLoading = false;
        _quickBoardOwner = owner;
        _quickBoardQuery = query.Trim();
        _quickBoardSelectionError = string.Empty;
        if (!sameQuery) _quickBoardAnchor = null;
        var generation = ++_quickBoardQueryGeneration;
        ConfigureQuickBoardWindow(owner, generation, sameQuery);
        if (sameQuery) await QuickBoardPages.RefreshFromAsync(_quickBoardAnchor);
        else await QuickBoardPages.LoadMoreAsync();
        await PublishQuickBoardWindowAsync(owner, generation);
    }

    private void ConfigureQuickBoardWindow(AgendaOwner owner, long generation, bool sameQuery)
    {
        string? stagedVersion = null;
        async Task<PageDto<AgendaBoardSummaryDto>> Read(TaskWindowRead window, CancellationToken token)
        {
            var version = stagedVersion ?? QuickBoardPages.CollectionVersion;
            if (window.Cursor is null && (window.AnchorTaskId is not null || window.BeforeTaskId is not null)
                && stagedVersion is null)
            {
                var seed = await ReadQuickBoardPageAsync(owner, generation, string.Empty, new(null), null, token, 1);
                stagedVersion = seed.CollectionVersion;
                version = stagedVersion;
            }
            var page = await ReadQuickBoardPageAsync(owner, generation, _quickBoardQuery, window, version, token);
            stagedVersion ??= page.CollectionVersion;
            return page;
        }
        TaskWindowBookmark Bookmark() => new(_quickBoardAnchor, new HashSet<int>());
        if (sameQuery) QuickBoardPages.Rebind(Read, () => OwnsQuickBoardWindow(generation), Bookmark);
        else
        {
            QuickBoardPages.Reset(Read, () => OwnsQuickBoardWindow(generation), Bookmark);
            QuickBoards.Clear();
        }
    }

    private async Task LoadQuickBoardWindowAsync(bool preceding = false)
    {
        if (!CanReadQuickBoards || _quickBoardOwner is not { } owner) return;
        var generation = _quickBoardQueryGeneration;
        if (preceding) await QuickBoardPages.LoadPreviousAsync();
        else await QuickBoardPages.LoadMoreAsync();
        if (!OwnsQuickBoardWindow(generation)) return;
        if (QuickBoardPages.RequiresRefresh && QuickBoardPages.ErrorStatusCode == HttpStatusCode.Conflict)
        {
            await RefreshQuickBoardsAsync(_quickBoardQuery);
            return;
        }
        await PublishQuickBoardWindowAsync(owner, generation);
    }

    private async Task<PageDto<AgendaBoardSummaryDto>> ReadQuickBoardPageAsync(AgendaOwner owner, long generation,
        string query, TaskWindowRead window, string? version, CancellationToken token, int pageSize = 50)
    {
        if (!OwnsQuickBoardWindow(generation)) throw new OperationCanceledException();
        try
        {
            var page = await ((IClientAgendaPageReader)_agendaService).ReadBoardChoicesPageAsync(new()
            {
                Scope = AgendaScope.Current, WorkspaceId = owner.WorkspaceId, Query = query,
                CollectionVersion = version, AnchorBoardId = window.AnchorTaskId, BeforeBoardId = window.BeforeTaskId
            }, new() { Cursor = window.Cursor, PageSize = pageSize }, token, owner.Account);
            if (!OwnsQuickBoardWindow(generation)) throw new OperationCanceledException();
            ValidateQuickBoardPage(page, pageSize, owner);
            return page;
        }
        catch (KanbanApiException error) when (error.StatusCode == HttpStatusCode.TooManyRequests)
        {
            if (OwnsQuickBoardWindow(generation))
                _quickBoardRetryAt = QuickBoardClock().Add(error.RetryAfter ?? TimeSpan.FromSeconds(1));
            throw;
        }
    }

    private static void ValidateQuickBoardPage(PageDto<AgendaBoardSummaryDto> page, int pageSize, AgendaOwner owner)
    {
        if (string.IsNullOrWhiteSpace(page.CollectionVersion) || page.Items.Count > pageSize
            || page.TotalCount is < 0 || page.TotalCount < page.Items.Count
            || page.Items.Select(row => row.Id).Distinct().Count() != page.Items.Count)
            throw new InvalidOperationException("The board destination response has an invalid page shape.");
        if (page.Items.Any(row => row.Id <= 0 || row.WorkspaceId != owner.WorkspaceId
            || row.ArchivedAt is not null || row.TaskCount < 0))
            throw new InvalidOperationException("The board destination response has an invalid scope.");
    }

    private async Task PublishQuickBoardWindowAsync(AgendaOwner owner, long generation)
    {
        if (!OwnsQuickBoardWindow(generation)) return;
        if (QuickBoardPages.IsAccessDenied)
        {
            RetireQuickBoardSelection();
            QuickBoards.Clear();
            NotifyQuickBoardState();
            return;
        }
        try
        {
            CommitAgenda(owner, () =>
            {
                if (generation != _quickBoardQueryGeneration) return;
                ReconcileQuickBoards();
                QuickBoardWindowChanged?.Invoke(this, EventArgs.Empty);
            });
            if (!QuickBoardPages.HasError) await ReconcileQuickBoardSelectionAsync();
        }
        catch (OperationCanceledException) { }
        NotifyQuickBoardState();
    }

    private async Task ReconcileQuickBoardSelectionAsync()
    {
        if (_selectedQuickBoard is null && QuickBoards.FirstOrDefault() is { } first)
        {
            await SelectQuickBoardAsync(first);
            return;
        }
        if (_selectedQuickBoard is not { } selected || _selectedQuickBoardVersion == QuickBoardPages.CollectionVersion) return;
        if (HasWholeQuickBoardCatalog()
            && !QuickBoardPages.Items.Any(row => row.Id == selected.Id))
        {
            RetireQuickBoardSelection();
            _quickBoardSelectionError = "The selected board is no longer available. Choose another board.";
            return;
        }
        await SelectQuickBoardAsync(selected);
    }

    private bool HasWholeQuickBoardCatalog() => _quickBoardQuery.Length == 0 && QuickBoardPages.IsComplete
        && !QuickBoardPages.HasEarlierResults && QuickBoardPages.TotalCount == QuickBoardPages.Items.Count;

    public async Task<bool> SelectQuickBoardAsync(AgendaBoardSummaryDto row)
    {
        if (!UsesAgendaPaging) return false;
        if (_quickBoardOwner is null) await RefreshQuickBoardsAsync();
        if (!CanSelectQuickBoard(row)) return false;
        var owner = _quickBoardOwner!;
        var version = QuickBoardPages.CollectionVersion!;
        var generation = _quickBoardQueryGeneration;
        var intent = ++_quickBoardSelectionIntent;
        _quickBoardSelectionRequest?.Cancel();
        _quickBoardSelectionRequest?.Dispose();
        using var request = new CancellationTokenSource();
        _quickBoardSelectionRequest = request;
        _quickBoardProofLoading = true;
        NotifyQuickBoardState();
        try
        {
            var selected = await ResolveQuickBoardChoiceAsync(row.Id, owner, generation, version, request.Token);
            if (!OwnsQuickBoardWindow(generation) || intent != _quickBoardSelectionIntent) return false;
            if (_selectedQuickBoard?.Id != selected.Id) CancelQuickColumnReads();
            _selectedQuickBoard = selected;
            _selectedQuickBoardVersion = version;
            _quickBoardSelectionError = string.Empty;
            return true;
        }
        catch (Exception) when (!OwnsQuickBoardWindow(generation) || request.IsCancellationRequested) { return false; }
        catch (KanbanApiException error) when (error.StatusCode == HttpStatusCode.NotFound && error.Code == "paging_resource_not_found")
        {
            await ConfirmMissingQuickBoardAsync(owner, generation, intent, version, request.Token);
            return false;
        }
        catch (KanbanApiException error) when (error.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.PaymentRequired or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            RetireQuickBoardAuthority(error.Message);
            return false;
        }
        catch (Exception error)
        {
            if (intent == _quickBoardSelectionIntent)
            {
                _selectedQuickBoardVersion = null;
                _quickBoardSelectionError = error.Message;
            }
            return false;
        }
        finally
        {
            if (ReferenceEquals(_quickBoardSelectionRequest, request))
            {
                _quickBoardSelectionRequest = null;
                _quickBoardProofLoading = false;
                NotifyQuickBoardState();
            }
        }
    }

    private bool CanSelectQuickBoard(AgendaBoardSummaryDto row) => _quickBoardOwner is { } owner
        && IsCurrent(owner) && row.WorkspaceId == owner.WorkspaceId && !QuickBoardPages.HasError
        && QuickBoardPages.CollectionVersion is not null && CanReadQuickBoards;

    private async Task<AgendaBoardSummaryDto> ResolveQuickBoardChoiceAsync(int id, AgendaOwner owner,
        long generation, string version, CancellationToken token)
    {
        if (QuickBoardPages.Items.FirstOrDefault(candidate => candidate.Id == id) is { } retained) return retained;
        var proof = await ReadQuickBoardPageAsync(owner, generation, string.Empty, new(null, id), version, token, 1);
        if (proof.CollectionVersion != version || proof.Items.FirstOrDefault()?.Id != id)
            throw new InvalidOperationException("The selected board proof changed. Refresh the boards.");
        return proof.Items[0];
    }

    private async Task ConfirmMissingQuickBoardAsync(AgendaOwner owner, long generation, long intent,
        string version, CancellationToken token)
    {
        try
        {
            var proof = await ReadQuickBoardPageAsync(owner, generation, string.Empty, new(null), null, token, 1);
            if (proof.CollectionVersion != version) throw new InvalidOperationException("The board authority proof changed.");
            if (!OwnsQuickBoardWindow(generation) || intent != _quickBoardSelectionIntent) return;
            RetireQuickBoardSelection();
            _quickBoardSelectionError = "The selected board is no longer available. Choose another board.";
        }
        catch (Exception) when (!OwnsQuickBoardWindow(generation) || token.IsCancellationRequested) { }
        catch (Exception error) { RetireQuickBoardAuthority(error.Message); }
    }

    private void RetireQuickBoardAuthority(string error)
    {
        QuickBoardPages.Clear();
        QuickBoards.Clear();
        RetireQuickBoardSelection();
        _quickBoardSelectionError = error;
    }

    private void RetireQuickBoardSelection()
    {
        _selectedQuickBoard = null;
        _selectedQuickBoardVersion = null;
        CancelQuickColumnReads();
    }

    public void CancelQuickBoardReads()
    {
        _quickBoardQueryGeneration++;
        _quickBoardSelectionIntent++;
        _quickBoardSelectionRequest?.Cancel();
        _quickBoardSelectionRequest?.Dispose();
        _quickBoardSelectionRequest = null;
        _quickBoardProofLoading = false;
        _quickBoardOwner = null;
        _quickBoardAnchor = null;
        _quickBoardRetryAt = null;
        _quickBoardSelectionError = string.Empty;
        QuickBoardPages.Clear();
        QuickBoards.Clear();
        RetireQuickBoardSelection();
        NotifyQuickBoardState();
    }

    private void NotifyQuickBoardState()
    {
        LoadMoreQuickBoardsCommand?.NotifyCanExecuteChanged();
        LoadPreviousQuickBoardsCommand?.NotifyCanExecuteChanged();
        RefreshQuickBoardsCommand?.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(QuickBoardCountText));
        OnPropertyChanged(nameof(QuickBoardError));
        OnPropertyChanged(nameof(SelectedQuickBoard));
        OnPropertyChanged(nameof(CanUseQuickBoard));
    }

    private void ReconcileQuickBoards()
    {
        // A stale cursor can replace the page, and access loss clears it. The rendered picker
        // must mirror that authorized snapshot rather than accumulate previously loaded rows.
        var incoming = QuickBoardPages.Items;
        for (var index = 0; index < incoming.Count; index++)
        {
            var row = incoming[index];
            var existing = QuickBoards.FirstOrDefault(board => board.Id == row.Id);
            if (existing is null) QuickBoards.Insert(index, row);
            else
            {
                var oldIndex = QuickBoards.IndexOf(existing);
                if (oldIndex != index) QuickBoards.Move(oldIndex, index);
                if (existing != row) QuickBoards[index] = row;
            }
        }
        while (QuickBoards.Count > incoming.Count) QuickBoards.RemoveAt(QuickBoards.Count - 1);
    }

    public async Task<bool> AddTaskAsync(AgendaBoardSummaryDto board, string column, string title, string description,
        string priority, DateTimeOffset? dueDate, TimeSpan? dueTime, string reminderTime)
    {
        if (!UsesAgendaPaging)
        {
            var local = Boards.FirstOrDefault(candidate => candidate.Id == board.Id);
            return local is not null && await AddTaskAsync(local, column, title, description, priority, dueDate, dueTime, reminderTime);
        }
        if (string.IsNullOrWhiteSpace(title) || !CanUseQuickBoard || _selectedQuickBoard?.Id != board.Id
            || _quickColumnBoard != board.Id || !QuickColumnPicker.CanUseSelection(column)) return false;
        var dueAt = TaskDatePresentation.ResolveLocalDateAndTime(dueDate, dueTime ?? TimeSpan.FromHours(17));
        var owner = RequireQuickTaskOwner(board);
        var columnProof = QuickColumnPicker.CaptureSelection(column);
        var boardIntent = _quickBoardSelectionIntent;
        var token = await QuickTaskTokenAsync(owner);
        if (!CanUseQuickBoard || boardIntent != _quickBoardSelectionIntent || _selectedQuickBoard?.Id != board.Id
            || _quickColumnBoard != board.Id || !QuickColumnPicker.IsSelectionCurrent(columnProof)) return false;
        var task = new TaskDto
        {
            BoardId = board.Id, Title = title, Description = description ?? string.Empty,
            Category = string.IsNullOrWhiteSpace(column) ? "Open" : column,
            ColorKey = string.IsNullOrWhiteSpace(priority) ? "Low" : priority,
            DueAt = dueAt,
            DueDate = dueDate?.ToString("d") ?? string.Empty, TimeDue = dueTime?.ToString(@"hh\:mm") ?? string.Empty,
            ReminderTime = string.IsNullOrWhiteSpace(reminderTime) ? "None" : reminderTime,
            DateCreated = DateTimeOffset.Now.ToString("O")
        };
        await _pagingApi!.SaveTaskAsync(board.WorkspaceId, task, accountAccessToken: token);
        if (!IsCurrent(owner)) throw new OperationCanceledException("The task destination changed.");
        await RefreshAsync();
        return true;
    }

    private AgendaOwner RequireQuickTaskOwner(AgendaBoardSummaryDto board)
    {
        if (_agendaOwner is not { } owner || !IsCurrent(owner) || owner.WorkspaceId != board.WorkspaceId
            || _pagingApi is null || _pagingTokens is null)
            throw new OperationCanceledException("Select a board in the current signed-in workspace.");
        return owner;
    }

    private async Task<string> QuickTaskTokenAsync(AgendaOwner owner)
    {
        var token = await _pagingTokens!.GetAccessTokenAsync();
        if (!IsCurrent(owner)) throw new OperationCanceledException("The task destination changed.");
        if (string.IsNullOrWhiteSpace(token)) throw new UnauthorizedAccessException("Sign in before creating a task.");
        return token;
    }
}
