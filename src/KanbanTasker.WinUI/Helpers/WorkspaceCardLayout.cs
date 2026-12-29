using System;

namespace KanbanTasker.WinUI.Helpers;

internal static class WorkspaceCardLayout
{
    private const double MinimumCardWidth = 320;
    private const double MaximumCardWidth = 420;
    private const double CardSpacing = 16;

    internal static double GetCardWidth(double availableWidth)
    {
        if (!double.IsFinite(availableWidth) || availableWidth <= 0)
        {
            return 0;
        }

        var columns = Math.Max(1, Math.Floor((availableWidth + CardSpacing) / (MinimumCardWidth + CardSpacing)));

        // Round down so fractional pixels cannot push the last card onto another row.
        return Math.Min(MaximumCardWidth,
            Math.Floor((availableWidth - CardSpacing * (columns - 1)) / columns));
    }
}
