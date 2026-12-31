using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace KanbanTasker.Presentation;

/// <summary>Observe work started by synchronous properties and UI notifications.</summary>
public static class UiTask
{
    public static async Task ObserveAsync(Task operation, [CallerMemberName] string caller = "")
    {
        try
        {
            await operation.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (operation.IsCanceled)
        {
            // A newer search or navigation superseded this operation.
        }
        catch (Exception error)
        {
            // The page loaders handle expected errors. Never log task or account data.
            Trace.TraceError("UI operation {0} failed ({1}).", caller, error.GetType().Name);
        }
    }
}
