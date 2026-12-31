using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class AiAssistantViewModel
{
    private string _contextSearchText = string.Empty;
    private bool _reconcilingContextOptions;
    private CancellationTokenSource? _contextSearchDelay;
    private long _contextQueryGeneration;
    private bool _contextReadsClosed;
    private KoraRequestOwner? _contextOptionsOwner;
    private int? _contextOptionsWorkspaceId;

    public AiContextPageCollection ContextPages { get; } = new();
    public IAsyncRelayCommand LoadMoreContextsCommand { get; private set; } = null!;
    public IAsyncRelayCommand RefreshContextsCommand { get; private set; } = null!;
    public IAsyncRelayCommand PreviousContextsCommand { get; private set; } = null!;
    public string ContextNextLabel => ContextPages.HasError ? "Retry boards" : "Next boards";
    public bool UsesPagedContextChoices => _workspaceContextProvider is IClientAiContextPageReader { UsesCloudContextPaging: true };
    public string ContextResultSummary => ContextPages.TotalCount is long total
        ? $"{ContextPages.Items.Count:N0} of {total:N0} matching boards" : string.Empty;

    public string ContextSearchText
    {
        get => _contextSearchText;
        set
        {
            if (SetProperty(ref _contextSearchText, value)) _ = UiTask.ObserveAsync(QueueContextSearchAsync());
        }
    }

    private void InitializeContextPaging()
    {
        LoadMoreContextsCommand = new AsyncRelayCommand(LoadMoreContextsAsync, () => !IsBusy && ContextPages.CanLoadMore);
        RefreshContextsCommand = new AsyncRelayCommand(BeginningContextsAsync, () => !IsBusy && ContextPages.CanRead);
        PreviousContextsCommand = new AsyncRelayCommand(PreviousContextsAsync, () => !IsBusy && ContextPages.CanLoadPrevious);
        ContextPages.PropertyChanged += (_, _) =>
        {
            LoadMoreContextsCommand.NotifyCanExecuteChanged();
            RefreshContextsCommand.NotifyCanExecuteChanged();
            PreviousContextsCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(ContextResultSummary));
            OnPropertyChanged(nameof(ContextNextLabel));
        };
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(IsBusy)) return;
            LoadMoreContextsCommand.NotifyCanExecuteChanged();
            RefreshContextsCommand.NotifyCanExecuteChanged();
            PreviousContextsCommand.NotifyCanExecuteChanged();
        };
        if (_workspaceContextProvider is IClientAiContextPageReader)
        {
            _backendSessionService.SessionChanged += ContextSessionChanged;
            _workspaceSelectionService.SelectedWorkspaceChanged += ContextWorkspaceChanged;
        }
    }

    private async Task QueueContextSearchAsync()
    {
        if (!UsesPagedContextChoices || _contextReadsClosed) return;
        var delay = new CancellationTokenSource();
        Interlocked.Exchange(ref _contextSearchDelay, delay)?.Cancel();
        _contextQueryGeneration++;
        ContextPages.CancelPendingRead();
        try
        {
            await Task.Delay(250, delay.Token);
            if (!delay.IsCancellationRequested && ReferenceEquals(_contextSearchDelay, delay))
                await ResetContextPagesAsync();
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested) { }
        finally
        {
            Interlocked.CompareExchange(ref _contextSearchDelay, null, delay);
            delay.Dispose();
        }
    }

    private async Task ResetContextPagesAsync()
    {
        _contextSearchDelay?.Cancel();
        if (!UsesPagedContextChoices || _contextReadsClosed || _workspaceSelectionService.CurrentWorkspaceId is not int workspaceId) return;
        var reader = (IClientAiContextPageReader)_workspaceContextProvider;
        var owner = CaptureRequestOwner();
        _contextOptionsOwner = owner;
        _contextOptionsWorkspaceId = workspaceId;
        var query = ContextSearchText.Trim();
        var generation = ++_contextQueryGeneration;
        ContextPages.Reset((read, token) => reader.ReadContextOptionsAsync(workspaceId, query,
            new PageRequest { PageSize = 50, Cursor = read.Cursor }, owner.Account, token, read.AnchorId, read.BeforeId),
            () => !_contextReadsClosed && generation == _contextQueryGeneration && IsRequestOwnerCurrent(owner)
                && _workspaceSelectionService.CurrentWorkspaceId == workspaceId);
        await LoadMoreContextsAsync();
    }

    private Task LoadMoreContextsAsync() => NavigateContextsAsync(ContextPages.LoadMoreAsync);
    private Task PreviousContextsAsync() => NavigateContextsAsync(ContextPages.LoadPreviousAsync);
    private async Task BeginningContextsAsync()
    {
        if (_contextSearchDelay is not null)
        {
            await ResetContextPagesAsync();
            return;
        }
        await NavigateContextsAsync(ContextPages.BeginningAsync);
    }

    private async Task NavigateContextsAsync(Func<Task> navigate)
    {
        if (IsBusy || _contextReadsClosed) return;
        var owner = _contextOptionsOwner;
        var workspaceId = _contextOptionsWorkspaceId;
        if (owner is null) return;
        if (!IsRequestOwnerCurrent(owner) || workspaceId != _workspaceSelectionService.CurrentWorkspaceId)
        {
            // Session events may arrive after a command; never rebase an old page on the new owner.
            ClearContextPages();
            if (UsesPagedContextChoices) await ResetContextPagesAsync();
            return;
        }

        var generation = _contextQueryGeneration;
        await navigate();
        if (_contextReadsClosed || generation != _contextQueryGeneration || !IsRequestOwnerCurrent(owner)
            || workspaceId != _workspaceSelectionService.CurrentWorkspaceId) return;
        if (owner.Account.AccountId is not int accountId) return;
        try
        {
            _backendSessionService.CommitAccountState(accountId, owner.Account.AuthenticationGeneration, () =>
            {
                if (_contextReadsClosed || generation != _contextQueryGeneration || !IsRequestOwnerCurrent(owner)
                    || workspaceId != _workspaceSelectionService.CurrentWorkspaceId) throw new OperationCanceledException();
                ReconcileContextOptions();
            });
        }
        catch (OperationCanceledException) { ClearContextPages(); }
    }

    private void ReconcileContextOptions()
    {
        if (ContextPages.IsAccessDenied)
        {
            ReplaceCollection(ContextOptions, [ClientAiWorkspaceContextOption.AllBoards]);
            SelectedContext = ClientAiWorkspaceContextOption.AllBoards;
            return;
        }
        var selected = SelectedContext;
        var choices = ContextPages.Items.Select(board => new ClientAiWorkspaceContextOption(board.Id, board.Name)).ToList();
        if (!selected.IsAllBoards && choices.All(choice => choice.BoardId != selected.BoardId)) choices.Insert(0, selected);
        choices.Insert(0, ClientAiWorkspaceContextOption.AllBoards);
        _reconcilingContextOptions = true;
        try { ReplaceCollection(ContextOptions, choices); }
        finally { _reconcilingContextOptions = false; }
        SelectedContext = choices.First(choice => choice.BoardId == selected.BoardId);
        NotifySelectedContextChanged();
    }

    private void ContextSessionChanged(object? sender, BackendSessionChangedEventArgs args) => ContextOwnerChanged();
    private void ContextWorkspaceChanged(object? sender, EventArgs args)
    {
        _workspaceRequestGeneration++;
        ContextOwnerChanged();
    }

    private void ContextOwnerChanged()
    {
        if (_contextReadsClosed || _contextOptionsOwner is null) return;
        if (IsRequestOwnerCurrent(_contextOptionsOwner) && _contextOptionsWorkspaceId == _workspaceSelectionService.CurrentWorkspaceId) return;
        ClearContextPages();
        if (UsesPagedContextChoices) _ = ResetContextPagesAsync();
    }

    private void ClearContextPages()
    {
        _contextQueryGeneration++;
        _contextOptionsOwner = null;
        _contextOptionsWorkspaceId = null;
        _contextSearchDelay?.Cancel();
        ContextPages.Clear();
        ReplaceCollection(ContextOptions, [ClientAiWorkspaceContextOption.AllBoards]);
        SelectedContext = ClientAiWorkspaceContextOption.AllBoards;
    }

    public void CancelContextReads()
    {
        _contextReadsClosed = true;
        ClearContextPages();
        if (_workspaceContextProvider is IClientAiContextPageReader)
        {
            _backendSessionService.SessionChanged -= ContextSessionChanged;
            _workspaceSelectionService.SelectedWorkspaceChanged -= ContextWorkspaceChanged;
        }
    }
}
