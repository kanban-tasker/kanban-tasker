global using KanbanTasker.WinUI.Helpers;

using Microsoft.UI.Dispatching;

namespace KanbanTasker.WinUI.Helpers;

/// <summary>Preserves queue priority and shutdown result; local diagnostics observe escaping callbacks.</summary>
internal static class ObservedDispatcherQueue
{
    public static bool TryEnqueueObserved(this DispatcherQueue dispatcher, DispatcherQueueHandler callback) =>
        dispatcher.TryEnqueueObserved(DispatcherQueuePriority.Normal, callback);

    public static bool TryEnqueueObserved(this DispatcherQueue dispatcher, DispatcherQueuePriority priority, DispatcherQueueHandler callback)
    {
        return Diagnostics.DesktopDiagnostics.TryEnqueueObserved(dispatcher, () => callback(), priority);
    }
}
