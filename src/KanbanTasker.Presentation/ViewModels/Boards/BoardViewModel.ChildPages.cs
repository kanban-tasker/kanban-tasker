using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    private Func<bool>? _isChildEditorCurrent;
    private int? _visibleStepId;
    private string? _stepWindowVersion;
    private int? _stepWindowFirstId;
    public event EventHandler? StepWindowChanged;
    private int? _visibleAttachmentId;
    private string? _attachmentWindowVersion;
    private int? _attachmentWindowFirstId;
    private bool _stepAutomaticRecoveryUsed;
    private bool _attachmentAutomaticRecoveryUsed;
    public event EventHandler? AttachmentWindowChanged;
    public ReversibleTaskWindowCollection<TaskStepDto> StepPages { get; } = new(step => step.Id);
    public ReversibleTaskWindowCollection<TaskAttachmentDto> AttachmentPages { get; } = new(attachment => attachment.Id);
    public int? VisibleStepId => _visibleStepId;
    public int? VisibleAttachmentId => _visibleAttachmentId;
    public IAsyncRelayCommand LoadMoreStepsCommand { get; private set; } = null!;
    public IAsyncRelayCommand LoadPreviousStepsCommand { get; private set; } = null!;
    public IAsyncRelayCommand RefreshStepsCommand { get; private set; } = null!;
    public IAsyncRelayCommand StartOfStepsCommand { get; private set; } = null!;
    public IAsyncRelayCommand LoadMoreAttachmentsCommand { get; private set; } = null!;
    public IAsyncRelayCommand LoadPreviousAttachmentsCommand { get; private set; } = null!;
    public IAsyncRelayCommand RefreshAttachmentsCommand { get; private set; } = null!;
    public IAsyncRelayCommand StartOfAttachmentsCommand { get; private set; } = null!;
    public string StepPageSummary => StepPages.TotalCount is long count
        ? $"Showing {StepPages.Items.Count:N0} of {count:N0} steps" : string.Empty;
    public string AttachmentPageSummary => AttachmentPages.TotalCount is long count
        ? $"Showing {AttachmentPages.Items.Count:N0} of {count:N0} attachments" : string.Empty;

    private void InitializeChildPaging()
    {
        LoadMoreStepsCommand = new AsyncRelayCommand(() => LoadStepPageAsync(false), () => StepPages.CanLoadMore && !IsStepBusy);
        LoadPreviousStepsCommand = new AsyncRelayCommand(() => LoadStepPageAsync(false, preceding: true), () => StepPages.CanLoadPrevious && !IsStepBusy);
        RefreshStepsCommand = new AsyncRelayCommand(() => LoadStepPageAsync(true), () => !StepPages.IsLoading && !IsStepBusy);
        StartOfStepsCommand = new AsyncRelayCommand(async () =>
        {
            _visibleStepId = null;
            await LoadStepPageAsync(true, fromStart: true);
        },
            () => !StepPages.IsLoading && !IsStepBusy);
        LoadMoreAttachmentsCommand = new AsyncRelayCommand(() => LoadAttachmentPageAsync(false), () => AttachmentPages.CanLoadMore);
        LoadPreviousAttachmentsCommand = new AsyncRelayCommand(() => LoadAttachmentPageAsync(false, preceding: true), () => AttachmentPages.CanLoadPrevious);
        RefreshAttachmentsCommand = new AsyncRelayCommand(() => LoadAttachmentPageAsync(true), () => !AttachmentPages.IsLoading);
        StartOfAttachmentsCommand = new AsyncRelayCommand(async () =>
        {
            _visibleAttachmentId = null;
            await LoadAttachmentPageAsync(true, fromStart: true);
        },
            () => !AttachmentPages.IsLoading);
        StepPages.PropertyChanged += (_, _) => NotifyChildPaging();
        AttachmentPages.PropertyChanged += (_, _) => NotifyChildPaging();
    }

    private void NotifyChildPaging()
    {
        LoadMoreStepsCommand.NotifyCanExecuteChanged();
        LoadPreviousStepsCommand.NotifyCanExecuteChanged();
        RefreshStepsCommand.NotifyCanExecuteChanged();
        StartOfStepsCommand.NotifyCanExecuteChanged();
        LoadMoreAttachmentsCommand.NotifyCanExecuteChanged();
        LoadPreviousAttachmentsCommand.NotifyCanExecuteChanged();
        RefreshAttachmentsCommand.NotifyCanExecuteChanged();
        StartOfAttachmentsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(StepPageSummary));
        OnPropertyChanged(nameof(AttachmentPageSummary));
    }

    private IClientTaskChildSession RequireChildSession() => RequireTaskSession() is IClientTaskChildSession session
        ? session : throw new InvalidOperationException("The backend checklist paging contract is unavailable.");

    private async Task<TaskDetailsSnapshot> ReadPagedEditorChildrenAsync(int taskId)
    {
        var session = RequireChildSession();
        var task = CurrentTask;
        var generation = _taskEditGeneration;
        var account = _pageAccount!;
        var workspaceId = _pageWorkspaceId;
        var commit = _commitPageOwner;
        var owner = _isPageOwnerCurrent;
        bool IsCurrent() => UsesTaskPages && ReferenceEquals(commit, _commitPageOwner) && owner?.Invoke() == true
            && generation == _taskEditGeneration && ReferenceEquals(CurrentTask, task) && task.ID == taskId && IsPaneOpen;
        _isChildEditorCurrent = IsCurrent;
        _visibleStepId = null;
        _stepWindowVersion = null;
        _stepWindowFirstId = null;
        _visibleAttachmentId = null;
        _attachmentWindowVersion = null;
        _attachmentWindowFirstId = null;
        _stepAutomaticRecoveryUsed = _attachmentAutomaticRecoveryUsed = false;
        StepPages.Reset((window, token) => session.ReadStepsPageAsync(workspaceId, taskId,
            new PageRequest { Cursor = window.Cursor, PageSize = ReversibleTaskWindowCollection<TaskStepDto>.PageSize },
            token, account, window.AnchorTaskId, window.BeforeTaskId), IsCurrent,
            () => new(_visibleStepId, new HashSet<int>()));
        AttachmentPages.Reset((window, token) => session.ReadAttachmentsPageAsync(workspaceId, taskId,
            new PageRequest { Cursor = window.Cursor, PageSize = ReversibleTaskWindowCollection<TaskAttachmentDto>.PageSize },
            token, account, window.AnchorTaskId, window.BeforeTaskId), IsCurrent,
            () => new(_visibleAttachmentId, new HashSet<int>()));
        await Task.WhenAll(StepPages.LoadMoreAsync(), AttachmentPages.LoadMoreAsync());
        if (!IsCurrent()) return new([], [], [], []);
        return new(StepPages.Items.ToList(), [], AttachmentPages.Items.ToList(), []);
    }

    private void ClearChildPages()
    {
        _isChildEditorCurrent = null;
        _visibleStepId = null;
        _stepWindowVersion = null;
        _stepWindowFirstId = null;
        _visibleAttachmentId = null;
        _attachmentWindowVersion = null;
        _attachmentWindowFirstId = null;
        StepPages.Clear();
        AttachmentPages.Clear();
        IsStepBusy = false;
        StepStatus = string.Empty;
    }

    private async Task LoadStepPageAsync(bool refresh, bool preceding = false, bool fromStart = false)
    {
        var owner = _isChildEditorCurrent;
        var commit = _commitPageOwner;
        if (owner?.Invoke() != true) return;
        await NavigateStepWindowAsync(refresh, preceding, fromStart, owner);
        if (owner() && ReferenceEquals(owner, _isChildEditorCurrent)) commit!(() => PublishStepWindow(owner, refresh));
    }

    private async Task NavigateStepWindowAsync(bool refresh, bool preceding, bool fromStart, Func<bool> owner)
    {
        if (refresh)
        {
            _stepAutomaticRecoveryUsed = false;
            await StepPages.RefreshFromAsync(fromStart ? null : _visibleStepId
                ?? (StepPages.HasEarlierResults ? StepPages.Items.FirstOrDefault()?.Id : null));
        }
        else if (preceding) await StepPages.LoadPreviousAsync();
        else await StepPages.LoadMoreAsync();
        if (owner() && StepPages.RequiresRefresh && StepPages.ErrorStatusCode == System.Net.HttpStatusCode.Conflict
            && !_stepAutomaticRecoveryUsed)
        {
            _stepAutomaticRecoveryUsed = true;
            await StepPages.RefreshFromAsync(_visibleStepId, refillRetained: false);
        }
    }

    private void PublishStepWindow(Func<bool> owner, bool refresh)
    {
        if (!owner()) throw new OperationCanceledException();
        var pending = CurrentTaskSteps.Where(step => step.Id == 0).ToList();
        var previous = CurrentTaskSteps.Where(step => step.Id > 0).DistinctBy(step => step.Id).ToDictionary(step => step.Id);
        var rows = StepPages.Items.Select(step =>
            previous.TryGetValue(step.Id, out var row) && row.Title == step.Title &&
            row.Position == step.Position && row.IsComplete == step.IsComplete && row.CompletedAt == step.CompletedAt
                ? row : step);
        ReconcileRows(CurrentTaskSteps, rows.Concat(pending).ToList());
        SynchronizeCurrentTaskSteps();
        OnPropertyChanged(nameof(HasTaskSteps));
        var firstId = StepPages.Items.FirstOrDefault()?.Id;
        var changed = _stepWindowVersion != StepPages.CollectionVersion || _stepWindowFirstId != firstId;
        _stepWindowVersion = StepPages.CollectionVersion;
        _stepWindowFirstId = firstId;
        if (refresh || changed) StepWindowChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task LoadAttachmentPageAsync(bool refresh, bool preceding = false, bool fromStart = false)
    {
        var owner = _isChildEditorCurrent;
        var commit = _commitPageOwner;
        if (owner?.Invoke() != true) return;
        await NavigateAttachmentWindowAsync(refresh, preceding, fromStart, owner);
        if (owner() && ReferenceEquals(owner, _isChildEditorCurrent)) commit!(() => PublishAttachmentWindow(owner, refresh));
    }

    private async Task NavigateAttachmentWindowAsync(bool refresh, bool preceding, bool fromStart, Func<bool> owner)
    {
        if (refresh)
        {
            _attachmentAutomaticRecoveryUsed = false;
            await AttachmentPages.RefreshFromAsync(fromStart ? null : _visibleAttachmentId
                ?? (AttachmentPages.HasEarlierResults ? AttachmentPages.Items.FirstOrDefault()?.Id : null));
        }
        else if (preceding) await AttachmentPages.LoadPreviousAsync();
        else await AttachmentPages.LoadMoreAsync();
        if (owner() && AttachmentPages.RequiresRefresh && AttachmentPages.ErrorStatusCode == System.Net.HttpStatusCode.Conflict
            && !_attachmentAutomaticRecoveryUsed)
        {
            _attachmentAutomaticRecoveryUsed = true;
            await AttachmentPages.RefreshFromAsync(_visibleAttachmentId, refillRetained: false);
        }
    }

    private void PublishAttachmentWindow(Func<bool> owner, bool refresh)
    {
        if (!owner()) throw new OperationCanceledException();
        var ids = AttachmentPages.Items.Select(row => row.Id).ToHashSet();
        foreach (var old in CurrentTaskAttachments.Where(row => row.Id > 0 && !ids.Contains(row.Id)).ToList())
            RemoveAttachmentDisplayItem(old);
        foreach (var attachment in AttachmentPages.Items)
        {
            var existing = CurrentTaskAttachments.FirstOrDefault(row => row.Id == attachment.Id);
            if (existing is null) AddAttachmentDisplayItem(attachment);
            else if (!ReferenceEquals(existing, attachment)) ReplaceAttachmentDisplayItem(existing, attachment);
        }
        var pending = CurrentTaskAttachments.Where(row => row.Id == 0).ToList();
        ReconcileRows(CurrentTaskAttachments, AttachmentPages.Items.Concat(pending).ToList());
        var attachments = CurrentTaskAttachments.Select(attachment => AttachmentItems.First(row =>
            ReferenceEquals(row.Attachment, attachment))).ToList();
        ReconcileRows(AttachmentItems, AttachmentItems.Where(row => row.IsUpload).Concat(attachments).ToList());
        var firstId = AttachmentPages.Items.FirstOrDefault()?.Id;
        var changed = _attachmentWindowVersion != AttachmentPages.CollectionVersion || _attachmentWindowFirstId != firstId;
        _attachmentWindowVersion = AttachmentPages.CollectionVersion;
        _attachmentWindowFirstId = firstId;
        if (refresh || changed) AttachmentWindowChanged?.Invoke(this, EventArgs.Empty);
    }

    public void CaptureAttachmentAnchor(int attachmentId)
    {
        if (_isChildEditorCurrent?.Invoke() != true) return;
        if (AttachmentPages.Items.Any(item => item.Id == attachmentId)) _visibleAttachmentId = attachmentId;
    }

    public bool OwnsAttachmentWindow(int taskId) =>
        CurrentTask.ID == taskId && _isChildEditorCurrent?.Invoke() == true;

    public void CaptureStepAnchor(int stepId)
    {
        if (_isChildEditorCurrent?.Invoke() != true) return;
        if (StepPages.Items.Any(item => item.Id == stepId)) _visibleStepId = stepId;
    }

    public bool OwnsStepWindow(int taskId) => OwnsAttachmentWindow(taskId);

    private async Task<TaskStepDto> AppendPagedStepAsync(TaskStepDto step)
    {
        var session = RequireChildSession();
        var account = _pageAccount!;
        var workspaceId = _pageWorkspaceId;
        var commit = _commitPageOwner;
        var owner = _isPageOwnerCurrent;
        var task = CurrentTask;
        var generation = _taskEditGeneration;
        void Verify()
        {
            if (!ReferenceEquals(commit, _commitPageOwner) || owner?.Invoke() != true)
                throw new OperationCanceledException("The board owner changed.");
            VerifyTaskEditor(task, generation);
        }
        Verify();
        // A just-created task has no checklist page yet. One bounded read obtains current authority.
        var page = await session.ReadStepsPageAsync(workspaceId, step.TaskId, new PageRequest { PageSize = 1 }, CancellationToken.None, account);
        Verify();
        var result = await session.AppendOwnedStepAsync(workspaceId, step.TaskId,
            new(step.Title, page.CollectionVersion), CancellationToken.None, account);
        Verify();
        return result.Step;
    }

    private async Task<TaskStepDto> SavePagedEditorStepAsync(TaskStepDto step)
    {
        if (step.Id == 0) return await AppendPagedStepAsync(step);
        var session = RequireTaskSession();
        var task = CurrentTask;
        var generation = _taskEditGeneration;
        var account = _pageAccount!;
        var workspaceId = _pageWorkspaceId;
        var commit = _commitPageOwner;
        var owner = _isPageOwnerCurrent;
        VerifyTaskEditor(task, generation);
        var saved = await session.SetOwnedStepCompletionAsync(workspaceId, step, CancellationToken.None, account);
        if (!ReferenceEquals(commit, _commitPageOwner) || owner?.Invoke() != true) throw new OperationCanceledException();
        VerifyTaskEditor(task, generation);
        return saved;
    }
}
