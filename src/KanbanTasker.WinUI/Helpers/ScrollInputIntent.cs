namespace KanbanTasker.WinUI.Helpers;

/// <summary>Recognizes fresh input for the intended scrolling axis.</summary>
internal static class ScrollInputIntent
{
    public static readonly System.TimeSpan Lifetime = System.TimeSpan.FromSeconds(1);

    public static bool TryGetWheelDirection(int delta, bool horizontalWheel, bool horizontalViewport,
        out bool preceding)
    {
        preceding = false;
        if (delta == 0 || horizontalWheel != horizontalViewport) return false;
        preceding = horizontalViewport ? delta < 0 : delta > 0;
        return true;
    }

    public static void ObserveScrollbarPress(bool originatedFromScrollbar, System.Action? observeIntent)
    {
        if (originatedFromScrollbar) observeIntent?.Invoke();
    }
}

internal sealed class ScrollbarPressIntent
{
    private System.DateTimeOffset _expires;
    public bool IsPending { get; private set; }

    public void Arm(bool scrollbarOrigin, System.DateTimeOffset now)
    {
        IsPending = scrollbarOrigin;
        _expires = now.Add(ScrollInputIntent.Lifetime);
    }

    public void Cancel() => IsPending = false;

    public bool TryResolveDirection(double previousOffset, double currentOffset, System.DateTimeOffset now, out bool preceding)
    {
        preceding = false;
        if (!IsPending) return false;
        if (now >= _expires) { Cancel(); return false; }
        if (currentOffset == previousOffset) return false;
        preceding = currentOffset < previousOffset;
        Cancel();
        return true;
    }
}
