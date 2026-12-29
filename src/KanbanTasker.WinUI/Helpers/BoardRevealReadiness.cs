using System;
using System.Collections.Generic;

namespace KanbanTasker.WinUI.Helpers;

internal static class BoardRevealReadiness
{
    internal readonly record struct Column(double Left, double Width, bool IsReady);

    public static bool AreVisibleColumnsReady(double viewportWidth, IEnumerable<Column> columns)
    {
        if (!double.IsFinite(viewportWidth) || viewportWidth <= 0)
        {
            return false;
        }

        var hasVisibleColumn = false;
        foreach (var column in columns)
        {
            if (!double.IsFinite(column.Left) || !double.IsFinite(column.Width) || column.Width <= 0)
            {
                return false;
            }

            if (column.Left + column.Width <= 0 || column.Left >= viewportWidth)
            {
                continue;
            }

            hasVisibleColumn = true;
            if (!column.IsReady)
            {
                return false;
            }
        }

        return hasVisibleColumn;
    }
}
