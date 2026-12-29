using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Services;

/// <summary>UI-thread owned agenda cache. Submitted writes outlive visual rows.</summary>
public sealed class AgendaChecklistCoordinator(IAgendaChecklistSessionFactory sessions)
{
    private readonly Dictionary<string, AgendaChecklistState> _entries = [];
    private readonly SemaphoreSlim _reads = new(4, 4);
    private long _clock;
    private readonly HashSet<ReversibleTaskWindowCollection<AgendaTaskDto>> _summaries = [];
    private readonly Dictionary<ReversibleTaskWindowCollection<AgendaTaskDto>, AgendaSummaryFence> _summaryFences = [];
    public event EventHandler<AgendaStepReceipt>? StepSaved;

    public IDisposable BindSummaryWindows(params ReversibleTaskWindowCollection<AgendaTaskDto>[] windows)
    {
        foreach (var window in windows) _summaries.Add(window);
        return new SummaryRegistration(() => { foreach (var window in windows) _summaries.Remove(window); });
    }

    private sealed class SummaryRegistration(Action release) : IDisposable
    {
        public void Dispose() => release();
    }

    public AgendaChecklistState Get(TaskCalendarItem item)
    {
        var session = sessions.Capture(item.WorkspaceId ?? 0, item.Task.Id);
        if (!_entries.TryGetValue(session.Identity, out var state))
        {
            state = new(session, ReadAsync, receipt => StepSaved?.Invoke(this, receipt), Trim,
                () => new AgendaSummaryHold(_summaries, _summaries.Contains, _summaryFences, session.WorkspaceId, session.TaskId));
            _entries.Add(session.Identity, state);
        }
        state.LastUsed = ++_clock;
        state.Retainers++;
        state.UseSummary(item.Task is AgendaTaskDto agenda ? agenda.ChecklistCount : item.Task.Steps.Count,
            item.Task is AgendaTaskDto counts ? counts.CompletedChecklistCount : item.Task.Steps.Count(step => step.IsComplete), item.Task.UpdatedAt);
        return state;
    }

    public void Release(AgendaChecklistState state, bool expanded = false)
    {
        state.ReleaseReader(expanded);
        Trim();
    }

    public void Detach(AgendaChecklistState state)
    {
        state.Retainers = Math.Max(0, state.Retainers - 1);
        Trim();
    }

    private void Trim()
    {
        foreach (var entry in _entries.Where(pair => pair.Value.Readers == 0 && !pair.Value.IsPending && !pair.Value.IsUncertain
                && (pair.Value.HasCachedDetails || pair.Value.Retainers == 0))
            .OrderByDescending(pair => pair.Value.LastUsed).Skip(50).ToArray())
        {
            if (entry.Value.Retainers > 0) entry.Value.ReleaseInactivePreview();
            else
            {
                entry.Value.Dispose();
                _entries.Remove(entry.Key);
            }
        }
    }

    private async Task<PageDto<TaskStepDto>> ReadAsync(IAgendaChecklistSession owner, TaskWindowRead seek, int size, CancellationToken token)
    {
        await _reads.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            if (!owner.IsCurrent) throw new OperationCanceledException("The agenda owner changed.");
            return await owner.ReadAsync(seek, size, token);
        }
        finally { _reads.Release(); }
    }
}

public sealed record AgendaStepReceipt(string Identity, int WorkspaceId, int TaskId, TaskStepDto Step);
