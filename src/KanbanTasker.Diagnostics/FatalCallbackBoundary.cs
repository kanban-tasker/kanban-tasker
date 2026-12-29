namespace KanbanTasker.Diagnostics;

/// <summary>Observes an exception escaping an owned native callback without handling or replacing it.</summary>
public static class FatalCallbackBoundary
{
    public static void Run(Action callback, Action<Exception> observe)
    {
        try { callback(); }
        catch (Exception exception) when (ObserveAndContinueSearch(exception, observe))
        {
            // The filter always returns false. Original exception propagation is preserved.
            throw;
        }
    }

    private static bool ObserveAndContinueSearch(Exception exception, Action<Exception> observe)
    {
        try { observe(exception); } catch (Exception) { /* Diagnostics must not replace the original failure. */ }
        return false;
    }
}
