using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Models;

public sealed class AgendaChecklistState : Observable, IDisposable
{
    private readonly IAgendaChecklistSession _owner;
    private readonly Func<IAgendaChecklistSession, TaskWindowRead, int, CancellationToken, Task<PageDto<TaskStepDto>>> _read;
    private readonly Action<AgendaStepReceipt> _saved;
    private readonly Action _settled;
    private readonly Func<AgendaSummaryHold> _holdSummaries;
    private TaskStepDto[] _firstSteps = [];
    private long _revision;
    private long _acceptedReadRevision;
    private (long Revision, string Version, long Total, long Completed)? _staged;
    private bool _hasAuthoritativeCounts;
    private (long Total, long Completed, DateTimeOffset? UpdatedAt)? _summary;
    private bool _stale;
    private int _expandedReaders;
    public long LastUsed { get; internal set; }
    public int Readers { get; private set; }
    public int Retainers { get; internal set; }
    public int? VisibleStepId { get; set; }
    public ReversibleTaskWindowCollection<TaskStepDto> Window { get; } = new(step => step.Id);
    public IReadOnlyList<TaskStepDto> Preview => Window.IsAccessDenied ? [] : _firstSteps;
    public long Total { get; private set; }
    public long Completed { get; private set; }
    public bool IsPending { get; private set; }
    public bool IsUncertain { get; private set; }
    public string SaveError { get; private set; } = "";
    public bool CanToggle => _owner.IsCurrent && !IsPending && !IsUncertain && !Window.IsAccessDenied && _hasAuthoritativeCounts;
    public string Progress => $"{Completed}/{Total} steps completed";
    public string Status => IsPending ? "Saving step…" : SaveError.Length > 0 ? SaveError : Window.Error;
    internal bool HasCachedDetails => _firstSteps.Length > 0 || Window.Items.Count > 0;

    internal void ReleaseInactivePreview()
    {
        if (Readers > 0 || IsPending || IsUncertain) return;
        _revision++;
        _staged = null;
        _firstSteps = [];
        VisibleStepId = null;
        BindWindow();
    }

    internal AgendaChecklistState(IAgendaChecklistSession owner,
        Func<IAgendaChecklistSession, TaskWindowRead, int, CancellationToken, Task<PageDto<TaskStepDto>>> read,
        Action<AgendaStepReceipt> saved, Action settled, Func<AgendaSummaryHold> holdSummaries)
    {
        _owner = owner; _read = read; _saved = saved; _settled = settled;
        _holdSummaries = holdSummaries;
        BindWindow();
        Window.StateChanged += (_, _) => Notify();
        Window.WindowChanged += (_, _) =>
        {
            if (!Window.HasEarlierResults) _firstSteps = Window.Items.Take(3).ToArray();
            if (_staged is { } count && count.Revision == _revision && count.Version == Window.CollectionVersion)
            { Total = count.Total; Completed = count.Completed; _hasAuthoritativeCounts = true; _stale = false; _staged = null; _acceptedReadRevision++; }
            Notify();
        };
    }

    internal void UseSummary(long total, long completed, DateTimeOffset? updatedAt)
    {
        var previous = _summary;
        _summary = (total, completed, updatedAt);
        if (IsPending || IsUncertain) return;
        if (previous is not null && previous != _summary)
        {
            // A receipt changes summary counts too; do not cancel its matching reconciliation read.
            if (_hasAuthoritativeCounts && Total == total && Completed == completed && previous.Value.UpdatedAt == updatedAt) return;
            _revision++;
            _staged = null;
            _stale = true;
            Window.CancelPendingRead();
        }
        else if (_hasAuthoritativeCounts) return;
        Total = total; Completed = completed;
        Notify();
    }

    public async Task ObserveAsync(bool expanded)
    {
        Readers++;
        if (expanded) _expandedReaders++;
        if (IsPending || IsUncertain || Window.IsLoading || Window.HasError && !_stale) return;
        if (_stale || !Window.Items.Any() || expanded) await RefreshAsync();
    }

    public void ReleaseReader(bool expanded = false)
    {
        Readers = Math.Max(0, Readers - 1);
        if (expanded) _expandedReaders = Math.Max(0, _expandedReaders - 1);
        if (Readers == 0) _expandedReaders = 0;
        if (Readers == 0 || expanded && _expandedReaders == 0) Window.CancelPendingRead();
        if (_expandedReaders == 0 && !IsPending && !IsUncertain) ReleaseExpandedWindow();
    }

    public async Task SetExpandedAsync(bool expanded)
    {
        _expandedReaders = Math.Max(0, _expandedReaders + (expanded ? 1 : -1));
        if (IsPending || IsUncertain) return;
        if (expanded) await RefreshAsync();
        else if (_expandedReaders == 0)
        {
            ReleaseExpandedWindow();
            VisibleStepId = null;
            if (Readers > 0) await RefreshAsync();
        }
    }

    public async Task RefreshAsync()
    {
        if (IsPending || !_owner.IsCurrent) return;
        var revision = _acceptedReadRevision;
        await Window.RefreshFromAsync(VisibleStepId, refillRetained: false);
        if (_owner.IsCurrent && !Window.HasError && !Window.IsLoading && _acceptedReadRevision > revision)
        { IsUncertain = false; SaveError = ""; Notify(); }
    }

    public Task MoreAsync(bool previous) => IsPending || IsUncertain || !_owner.IsCurrent ? Task.CompletedTask
        : previous ? Window.LoadPreviousAsync() : Window.LoadMoreAsync();

    public async Task ToggleAsync(int id, bool complete)
    {
        var previous = Window.Items.FirstOrDefault(step => step.Id == id) ?? Preview.FirstOrDefault(step => step.Id == id);
        if (!CanToggle || previous is null || previous.IsComplete == complete) return;
        _revision++;
        _staged = null;
        Window.CancelPendingRead();
        IsPending = true; SaveError = ""; Notify();
        using var summaries = _holdSummaries();
        var before = Completed;
        Project(Copy(previous, complete), before + (complete ? 1 : -1));
        var submitted = false;
        var confirmed = false;
        try
        {
            var owned = await _owner.ReadOwnedStepAsync(id);
            if (!_owner.IsCurrent) throw new OperationCanceledException("The agenda owner changed.");
            submitted = true;
            var saved = await _owner.SaveAsync(Copy(owned, complete));
            if (saved.TaskId != _owner.TaskId || saved.Id != id) throw new InvalidDataException("Unexpected checklist receipt.");
            confirmed = true;
            if (_owner.IsCurrent)
            {
                Project(saved, before + (saved.IsComplete ? 1 : 0) - (previous.IsComplete ? 1 : 0));
                try { summaries.Accept(Total, Completed); }
                catch { /* A detached summary cannot undo the authoritative step receipt. */ }
                try { _saved(new(_owner.Identity, _owner.WorkspaceId, _owner.TaskId, saved)); }
                catch { /* A detached view cannot undo a successful save. */ }
            }
        }
        catch (Exception error)
        {
            if (_owner.IsCurrent)
            {
                Project(previous, before);
                IsUncertain = submitted && !IsDefiniteRejection(error);
                SaveError = IsUncertain ? "Save could not be confirmed. Refresh steps before trying again." : "Step could not be saved. Try again.";
            }
        }
        finally { summaries.Dispose(); IsPending = false; Notify(); }
        if (confirmed && Readers > 0 && _owner.IsCurrent) await RefreshAsync();
        if (_expandedReaders == 0 && !IsUncertain) ReleaseExpandedWindow();
        _settled();
    }

    private static bool IsDefiniteRejection(Exception error) => error is AgendaStepRejectedException || error is KanbanApiException { StatusCode: { } status }
        && (int)status is >= 400 and < 500 && status != HttpStatusCode.RequestTimeout;

    private void Project(TaskStepDto step, long completed)
    {
        _firstSteps = _firstSteps.Select(item => item.Id == step.Id ? step : item).ToArray();
        var rows = Window.Items.Select(item => item.Id == step.Id ? step : item).ToArray();
        Window.ApplyReceiptProjection(rows, 0, false, false);
        Completed = Math.Clamp(completed, 0, Total);
        Notify();
    }

    private void BindWindow() => Window.Reset(async (seek, token) =>
    {
        var revision = _revision;
        if (IsPending || Readers == 0) throw new OperationCanceledException();
        var page = await _read(_owner, seek, _expandedReaders > 0 ? 50 : 3, token);
        token.ThrowIfCancellationRequested();
        if (!_owner.IsCurrent || revision != _revision) throw new OperationCanceledException();
        if (seek.Cursor is null)
        {
            if (page.TotalCount is not long total || page.StepCounts is not { } counts || total is < 0 or > int.MaxValue || counts.CompletedCount < 0 || counts.CompletedCount > total)
                throw new InvalidDataException("Complete checklist counts are unavailable.");
            _staged = (revision, page.CollectionVersion, total, counts.CompletedCount);
        }
        return page;
    }, () => _owner.IsCurrent && !IsPending && Readers > 0, () => new(VisibleStepId, new HashSet<int>()));

    private void ReleaseExpandedWindow()
    {
        if (Window.Items.Count <= 3 && !Window.HasEarlierResults) return;
        // Keep confirmed rows and counts readable even if the next preview read fails.
        Window.ApplyReceiptProjection(_firstSteps, 0, false, true);
        VisibleStepId = null;
        Notify();
    }

    private void Notify()
    {
        foreach (var name in new[] { nameof(Window), nameof(Preview), nameof(Total), nameof(Completed), nameof(Progress), nameof(IsPending), nameof(IsUncertain), nameof(CanToggle), nameof(Status) })
            OnPropertyChanged(name);
    }

    private static TaskStepDto Copy(TaskStepDto step, bool complete) => new()
    { Id = step.Id, TaskId = step.TaskId, Title = step.Title, Position = step.Position, IsComplete = complete,
        CompletedAt = complete ? step.CompletedAt ?? DateTimeOffset.Now : null };
    public void Dispose() => Window.Dispose();
}
