namespace KanbanTasker.WinUI.Helpers;

internal static class PageContentSpacing
{
    // Use the page viewport, not an inner pane or capped form, for every page.
    internal static double GetHorizontalInset(double pageWidth) =>
        pageWidth >= 900 ? 24 : pageWidth >= 600 ? 16 : 12;
}
