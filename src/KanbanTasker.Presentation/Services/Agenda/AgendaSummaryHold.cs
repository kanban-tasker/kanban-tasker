using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Services;

/// <summary>Fences only captured agenda readers; a step receipt never advances their collection version.</summary>
internal sealed class AgendaSummaryHold : IDisposable
{
    private readonly List<(ReversibleTaskWindowCollection<AgendaTaskDto> Window, AgendaTaskDto Task, AgendaSummaryFence Fence)> _held = [];
    private readonly Func<ReversibleTaskWindowCollection<AgendaTaskDto>, bool> _registered;
    private readonly Dictionary<ReversibleTaskWindowCollection<AgendaTaskDto>, AgendaSummaryFence> _fences;
    private bool _disposed;

    internal AgendaSummaryHold(IEnumerable<ReversibleTaskWindowCollection<AgendaTaskDto>> windows,
        Func<ReversibleTaskWindowCollection<AgendaTaskDto>, bool> registered,
        Dictionary<ReversibleTaskWindowCollection<AgendaTaskDto>, AgendaSummaryFence> fences, int workspaceId, int taskId)
    {
        _registered = registered;
        _fences = fences;
        foreach (var window in windows.ToArray())
        {
            var task = window.Items.FirstOrDefault(row => row.Id == taskId && row.WorkspaceId == workspaceId);
            if (task is null) continue;
            if (!fences.TryGetValue(window, out var fence) || !ReferenceEquals(window.AcceptPublication, fence.Hold))
            {
                fence = new(window.AcceptPublication);
                fences[window] = fence;
            }
            fence.Users++;
            window.CancelPendingRead();
            window.AcceptPublication = fence.Hold;
            _held.Add((window, task, fence));
        }
    }

    internal void Accept(long total, long completed)
    {
        foreach (var entry in _held)
        {
            if (!_registered(entry.Window) || !ReferenceEquals(entry.Window.AcceptPublication, entry.Fence.Hold)
                || !entry.Window.Items.Contains(entry.Task)) continue;
            entry.Task.ChecklistCount = checked((int)total);
            entry.Task.CompletedChecklistCount = checked((int)completed);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var entry in _held)
        {
            if (--entry.Fence.Users != 0) continue;
            if (ReferenceEquals(entry.Window.AcceptPublication, entry.Fence.Hold))
            {
                // Also fence reads begun while publication was held, before restoring it.
                entry.Window.CancelPendingRead();
                entry.Window.AcceptPublication = entry.Fence.Previous;
            }
            if (_fences.TryGetValue(entry.Window, out var current) && ReferenceEquals(current, entry.Fence))
                _fences.Remove(entry.Window);
        }
    }
}

internal sealed class AgendaSummaryFence(Func<IReadOnlyList<AgendaTaskDto>, bool>? previous)
{
    internal Func<IReadOnlyList<AgendaTaskDto>, bool>? Previous { get; } = previous;
    internal Func<IReadOnlyList<AgendaTaskDto>, bool> Hold { get; } = _ => false;
    internal int Users { get; set; }
}
