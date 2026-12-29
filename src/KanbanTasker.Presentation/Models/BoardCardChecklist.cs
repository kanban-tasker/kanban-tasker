using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Models;

/// <summary>Read-only expansion for a board card. Mutations stay owned by BoardViewModel.</summary>
public sealed class BoardCardChecklist : Observable
{
    private readonly KanbanTaskCard _card;
    private readonly Func<TaskWindowRead, CancellationToken, Task<PageDto<TaskStepDto>>> _read;
    private readonly Func<bool> _current;
    private IReadOnlyList<KanbanStepPreview> _preview;
    private bool _accessDenied;
    private IReadOnlyList<KanbanStepPreview> _steps;
    private long _revision;
    private bool _pending;
    private bool _reconcile;
    private bool _refreshBeforePaging;
    private int? _anchor;
    private (long Revision, PageDto<TaskStepDto> Page)? _staged;
    public ReversibleTaskWindowCollection<TaskStepDto> Window { get; } = new(step => step.Id);
    public IReadOnlyList<KanbanStepPreview> Steps => _accessDenied || Window.IsAccessDenied ? [] : IsExpanded ? _steps : _preview;
    public bool IsExpanded { get; private set; }
    public bool CanToggle => !_pending && !_reconcile && !_accessDenied && !Window.IsAccessDenied && _current();
    public string ExpansionText => IsExpanded ? "Show less" : _reconcile || _accessDenied ? "Refresh steps" : _card.HiddenStepText;
    public bool HasMore => IsExpanded && Window.HasMore && !Window.HasError;
    public bool HasPrevious => IsExpanded && Window.HasEarlierResults;
    public bool HasPaging => HasMore || HasPrevious;
    public bool HasError => IsExpanded && (Window.HasError || _reconcile);
    public bool HasExpansion => IsExpanded || _card.HasHiddenSteps || _reconcile || _accessDenied;
    public string Error => Window.HasError ? Window.Error : _reconcile ? "Refresh steps before making another change." : "";
    public IAsyncRelayCommand ToggleExpansionCommand { get; }
    public IAsyncRelayCommand MoreCommand { get; }
    public IAsyncRelayCommand PreviousCommand { get; }
    public IAsyncRelayCommand RefreshCommand { get; }

    public BoardCardChecklist(KanbanTaskCard card,
        Func<TaskWindowRead, CancellationToken, Task<PageDto<TaskStepDto>>> read, Func<bool> current)
    {
        _card = card; _preview = card.StepPreview; _steps = _preview; _read = read; _current = current;
        ToggleExpansionCommand = new AsyncRelayCommand(ToggleExpansionAsync);
        MoreCommand = new AsyncRelayCommand(() => NavigateAsync(false), () => !_pending && !Window.IsLoading);
        PreviousCommand = new AsyncRelayCommand(() => NavigateAsync(true), () => !_pending && !Window.IsLoading);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !_pending && !Window.IsLoading);
        Window.WindowChanged += (_, _) => Publish();
        Window.StateChanged += (_, _) => { if (Window.IsAccessDenied) _accessDenied = true; Notify(); };
    }

    public async Task ToggleExpansionAsync()
    {
        if (IsExpanded) { Release(); return; }
        if (!_current()) return;
        IsExpanded = true;
        if (!_pending) BindWindow();
        Notify();
        if (!_pending) await RefreshAsync();
    }

    private void BindWindow() => Window.Reset(async (seek, token) =>
    {
        var revision = _revision;
        var page = await _read(seek, token);
        if (revision == _revision) _staged = (revision, page);
        return page;
    }, () => IsExpanded && !_pending && _current(), () => new(_anchor, new HashSet<int>()));

    public void Release()
    {
        IsExpanded = false;
        _revision++;
        _staged = null;
        Window.CancelPendingRead();
        if (!_pending) { Window.Clear(); _steps = _preview; }
        Notify();
    }

    public bool BeginMutation()
    {
        if (!CanToggle) return false;
        _pending = true;
        _revision++;
        _staged = null;
        Window.CancelPendingRead();
        Notify();
        return true;
    }

    public void EndMutation(KanbanStepPreview step, bool confirmed)
    {
        _pending = false;
        if (_current())
        {
            foreach (var row in _preview.Concat(_steps).Where(row => row.Id == step.Id)) row.IsComplete = step.IsComplete;
            var rows = Window.Items.Select(row => row.Id == step.Id
                ? new TaskStepDto { Id = row.Id, TaskId = row.TaskId, Title = row.Title, Position = row.Position,
                    IsComplete = step.IsComplete, CompletedAt = step.IsComplete ? DateTimeOffset.Now : null } : row).ToArray();
            if (Window.PrepareReceiptProjection(rows) is { } projection)
                Window.ApplyReceiptProjection(projection, 0, false, false);
            // A receipt is not a fresh collection version. Reads after either outcome reconcile first.
            _reconcile = !confirmed;
            _refreshBeforePaging = true;
        }
        if (!IsExpanded) { Window.Clear(); _steps = _preview; }
        else if (Window.CollectionVersion is null) BindWindow();
        Notify();
    }

    public async Task ApplyEditorPreviewAsync(IReadOnlyList<KanbanStepPreview> preview)
    {
        _preview = preview;
        if (IsExpanded) await RefreshAsync();
        else _steps = preview;
        Notify();
    }

    public async Task RefreshAsync()
    {
        if (_pending || !IsExpanded || !_current()) return;
        _revision++;
        _staged = null;
        await Window.RefreshFromAsync(Window.HasEarlierResults ? Window.Items.FirstOrDefault()?.Id : null, refillRetained: false);
    }

    private async Task NavigateAsync(bool previous)
    {
        if (_pending || !IsExpanded || !_current()) return;
        if (_reconcile || _refreshBeforePaging || Window.RequiresRefresh) { await RefreshAsync(); return; }
        _revision++;
        _staged = null;
        _anchor = previous ? Window.Items.FirstOrDefault()?.Id : Window.Items.LastOrDefault()?.Id;
        if (previous) await Window.LoadPreviousAsync();
        else await Window.LoadMoreAsync();
    }

    private void Publish()
    {
        var existing = _preview.Concat(_steps).DistinctBy(row => row.Id).ToDictionary(row => row.Id);
        _steps = Window.Items.Select(step =>
        {
            if (!existing.TryGetValue(step.Id, out var row) || row.Title != step.Title || row.Position != step.Position)
                row = new KanbanStepPreview { Id = step.Id, TaskId = step.TaskId, Title = step.Title, Position = step.Position };
            row.IsComplete = step.IsComplete;
            return row;
        }).ToArray();
        if (_staged is { } staged && staged.Revision == _revision && staged.Page.CollectionVersion == Window.CollectionVersion)
        {
            if (staged.Page.StepCounts is { } counts) _card.CompletedStepCount = (int)counts.CompletedCount;
            if (staged.Page.TotalCount is { } total) _card.StepCount = checked((int)total);
            if (!Window.HasEarlierResults)
            {
                _preview = _steps.Take(3).ToArray();
                _card.StepPreview = _preview;
            }
            _accessDenied = false;
            _reconcile = false;
            _refreshBeforePaging = false;
            _staged = null;
        }
        Notify();
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(Steps)); OnPropertyChanged(nameof(IsExpanded)); OnPropertyChanged(nameof(CanToggle));
        OnPropertyChanged(nameof(ExpansionText)); OnPropertyChanged(nameof(HasMore)); OnPropertyChanged(nameof(HasPrevious));
        OnPropertyChanged(nameof(HasError)); OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(HasExpansion));
        OnPropertyChanged(nameof(HasPaging));
        MoreCommand.NotifyCanExecuteChanged(); PreviousCommand.NotifyCanExecuteChanged(); RefreshCommand.NotifyCanExecuteChanged();
    }
}
