namespace KanbanTasker.WinUI.Helpers;

/// <summary>Retained rows remain scrollable during a read; only structural restoration suppresses capture.</summary>
internal static class ViewportCapture
{
    public static bool CanCapture(bool isLoaded, bool isPaged, bool structuralRestorePending) =>
        isLoaded && isPaged && !structuralRestorePending;
}
