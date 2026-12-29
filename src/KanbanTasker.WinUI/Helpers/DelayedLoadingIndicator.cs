namespace KanbanTasker.WinUI.Helpers;

internal sealed class DelayedLoadingIndicator
{
    internal static readonly System.TimeSpan Delay = System.TimeSpan.FromMilliseconds(250);
    private System.DateTimeOffset? _started;

    public void SetLoading(bool loading, System.DateTimeOffset now)
    {
        if (!loading) _started = null;
        else _started ??= now;
    }

    public bool IsVisible(System.DateTimeOffset now) => _started is { } started && now - started >= Delay;
    public void Cancel() => _started = null;
}
