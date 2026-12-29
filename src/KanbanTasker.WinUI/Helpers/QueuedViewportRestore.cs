namespace KanbanTasker.WinUI.Helpers;

/// <summary>Fresh input supersedes a deferred structural viewport correction.</summary>
internal sealed class QueuedViewportRestore
{
    private long _intentGeneration;
    private long? _queuedGeneration;
    public bool IsQueued => _queuedGeneration.HasValue;

    public void ObserveUserIntent()
    {
        _intentGeneration++;
        _queuedGeneration = null;
    }

    public void Queue(System.Action<System.Action> dispatch, System.Action restore)
        => TryQueue(callback => { dispatch(callback); return true; }, restore);

    public void TryQueue(System.Func<System.Action, bool> dispatch, System.Action restore)
    {
        if (IsQueued) return;
        var generation = _intentGeneration;
        _queuedGeneration = generation;
        var accepted = dispatch(() =>
        {
            if (_queuedGeneration != generation || _intentGeneration != generation) return;
            _queuedGeneration = null;
            restore();
        });
        if (!accepted && _queuedGeneration == generation) _queuedGeneration = null;
    }
}
