using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    private IClientBoardPageReader? _cloudPageReader;
    private int _pageWorkspaceId;
    private ClientBillingAccountContext? _pageAccount;
    private Func<bool>? _isPageOwnerCurrent;
    private Action<Action>? _commitPageOwner;
    private int? _activityPageTaskId;
    private Func<bool>? _activityPageIsCurrent;
    private Action<Action>? _activityPageCommit;
    private int? _visibleActivityId;
    private string? _activityWindowVersion;
    private int? _activityWindowFirstId;
    public event EventHandler? ActivityWindowChanged;

    public ReversibleTaskWindowCollection<TaskActivityEntryDto> ActivityPages { get; } = new(item => item.Id);
    public int? VisibleActivityId => _visibleActivityId;
    public IAsyncRelayCommand LoadOlderActivityCommand { get; private set; } = null!;
    public IAsyncRelayCommand LoadNewerActivityCommand { get; private set; } = null!;
    public IAsyncRelayCommand RefreshActivityPagesCommand { get; private set; } = null!;
    public IAsyncRelayCommand StartOfActivityCommand { get; private set; } = null!;
    public bool UsesActivityPaging => _cloudPageReader is not null && _isPageOwnerCurrent?.Invoke() == true;
    public string ActivityResultSummary => ActivityPages.TotalCount is long count
        ? $"Showing {ActivityPages.Items.Count:N0} of {count:N0} updates" : string.Empty;

    private void InitializeActivityPaging()
    {
        LoadOlderActivityCommand = new AsyncRelayCommand(LoadOlderActivityAsync, () => ActivityPages.CanLoadMore);
        LoadNewerActivityCommand = new AsyncRelayCommand(LoadNewerActivityAsync, () => ActivityPages.CanLoadPrevious);
        RefreshActivityPagesCommand = new AsyncRelayCommand(RefreshPagedActivityAsync, () => !ActivityPages.IsLoading);
        StartOfActivityCommand = new AsyncRelayCommand(async () =>
        {
            _visibleActivityId = null;
            await ActivityPages.RefreshFromAsync(null, refillRetained: false);
            PublishActivityPages(refresh: true);
        }, () => !ActivityPages.IsLoading);
        ActivityPages.PropertyChanged += (_, _) =>
        {
            LoadOlderActivityCommand.NotifyCanExecuteChanged();
            LoadNewerActivityCommand.NotifyCanExecuteChanged();
            RefreshActivityPagesCommand.NotifyCanExecuteChanged();
            StartOfActivityCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(ActivityResultSummary));
        };
    }

    public void ConfigureCloudPaging(IClientBoardPageReader reader, int workspaceId, ClientBillingAccountContext account,
        Func<bool> isOwnerCurrent, Action<Action> commit)
    {
        if (_boardLoadErrorStatusCode == System.Net.HttpStatusCode.TooManyRequests) LoadErrorMessage = string.Empty;
        _pendingCardMoves.Clear();
        _savedCardMoveReceipts.Clear();
        _cardMoveOwnershipGeneration++;
        if (_pageAccount != account || _pageWorkspaceId != workspaceId)
        {
            ClearPreviousCopyOwner();
            IsActivityBusy = false;
        }
        _cloudPageReader = reader;
        _pageWorkspaceId = workspaceId;
        _pageAccount = account;
        _isPageOwnerCurrent = isOwnerCurrent;
        _commitPageOwner = commit;
        OnPropertyChanged(nameof(UsesActivityPaging));
        OnPropertyChanged(nameof(UsesNotePaging));
        NotifyBoardCooldownFeedback();
    }

    private void ResetActivityPages(int taskId)
    {
        _activityPageTaskId = taskId;
        _visibleActivityId = null;
        _activityWindowVersion = null;
        _activityWindowFirstId = null;
        var reader = _cloudPageReader!;
        var workspaceId = _pageWorkspaceId;
        var account = _pageAccount!;
        var commit = _commitPageOwner;
        var owner = _isPageOwnerCurrent;
        var editor = CurrentTask;
        var generation = _taskEditGeneration;
        _activityPageCommit = commit;
        _activityPageIsCurrent = () => ReferenceEquals(commit, _commitPageOwner) && owner?.Invoke() == true
            && ReferenceEquals(editor, CurrentTask) && generation == _taskEditGeneration;
        ActivityPages.Reset((window, token) => reader.ReadActivityPageAsync(workspaceId, taskId,
            new PageRequest { Cursor = window.Cursor, PageSize = ReversibleTaskWindowCollection<TaskActivityEntryDto>.PageSize },
            token, account, window.AnchorTaskId, window.BeforeTaskId),
            () => IsActivityPageCurrent(taskId), () => new(_visibleActivityId, new HashSet<int>()));
    }

    private bool IsActivityPageCurrent(int taskId) => UsesActivityPaging && _activityPageIsCurrent?.Invoke() == true
        && CurrentTask.ID == taskId && IsPaneOpen;

    private async Task LoadFirstActivityPageAsync(int taskId)
    {
        if (!UsesActivityPaging || taskId <= 0) return;
        ResetActivityPages(taskId);
        await LoadOlderActivityAsync();
    }

    private async Task LoadOlderActivityAsync()
    {
        await ActivityPages.LoadMoreAsync();
        await RecoverChangedActivityWindowAsync();
        PublishActivityPages();
    }

    private async Task LoadNewerActivityAsync()
    {
        await ActivityPages.LoadPreviousAsync();
        await RecoverChangedActivityWindowAsync();
        PublishActivityPages();
    }

    private async Task RefreshPagedActivityAsync()
    {
        if (!UsesActivityPaging || CurrentTask.ID <= 0) return;
        if (_activityPageTaskId != CurrentTask.ID) ResetActivityPages(CurrentTask.ID);
        await ActivityPages.RefreshFromAsync(_visibleActivityId
            ?? (ActivityPages.HasEarlierResults ? ActivityPages.Items.FirstOrDefault()?.Id : null));
        await RecoverChangedActivityWindowAsync();
        PublishActivityPages(refresh: true);
    }

    private Task RecoverChangedActivityWindowAsync() =>
        IsActivityPageCurrent(CurrentTask.ID) && ActivityPages.RequiresRefresh
            && ActivityPages.ErrorStatusCode == System.Net.HttpStatusCode.Conflict
        ? ActivityPages.RefreshFromAsync(_visibleActivityId, refillRetained: false)
        : Task.CompletedTask;

    private void PublishActivityPages(bool refresh = false)
    {
        if (_activityPageTaskId is not int taskId || !IsActivityPageCurrent(taskId)) return;
        try
        {
            _activityPageCommit!(() =>
            {
                if (!IsActivityPageCurrent(taskId)) throw new OperationCanceledException();
                ReconcileActivityPageRows();
                UpdateRecentActivityContext(taskId);
                OnPropertyChanged(nameof(HasTaskActivity));
                var firstId = ActivityPages.Items.FirstOrDefault()?.Id;
                var changed = _activityWindowVersion != ActivityPages.CollectionVersion || _activityWindowFirstId != firstId;
                _activityWindowVersion = ActivityPages.CollectionVersion;
                _activityWindowFirstId = firstId;
                if (refresh || changed) ActivityWindowChanged?.Invoke(this, EventArgs.Empty);
            });
        }
        catch (OperationCanceledException) when (!IsActivityPageCurrent(taskId)) { ActivityPages.Clear(); }
    }

    private void ReconcileActivityPageRows()
    {
        var rows = ActivityPages.Items;
        for (var index = 0; index < rows.Count; index++)
        {
            var old = CurrentTaskActivityEntries.FirstOrDefault(item => item.Id == rows[index].Id);
            var oldIndex = old is null ? -1 : CurrentTaskActivityEntries.IndexOf(old);
            if (oldIndex >= 0 && oldIndex != index) CurrentTaskActivityEntries.Move(oldIndex, index);
            if (index < CurrentTaskActivityEntries.Count) CurrentTaskActivityEntries[index] = rows[index];
            else CurrentTaskActivityEntries.Add(rows[index]);
        }
        while (CurrentTaskActivityEntries.Count > rows.Count)
            CurrentTaskActivityEntries.RemoveAt(CurrentTaskActivityEntries.Count - 1);
    }

    public void CancelPagedReads()
    {
        _taskEditGeneration++;
        ActivityPages.CancelPendingRead();
        NotePages.CancelPendingRead();
        StepPages.CancelPendingRead();
        AttachmentPages.CancelPendingRead();
        BoardTaskPages.CancelPendingReads();
        if (_usesTaskPages) _isInitialized = false;
    }

    private void InvalidateActivityPages()
    {
        ActivityPages.Clear();
        _activityPageTaskId = null;
        _activityPageIsCurrent = null;
        _activityPageCommit = null;
    }

    public void CaptureActivityAnchor(int activityId)
    {
        if (!IsActivityPageCurrent(CurrentTask.ID)) return;
        if (ActivityPages.Items.Any(item => item.Id == activityId)) _visibleActivityId = activityId;
    }

    public bool OwnsActivityWindow(int taskId) => IsActivityPageCurrent(taskId);
}
