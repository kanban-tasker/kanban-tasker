using System;

namespace KanbanTasker.Presentation.Models;

/// <summary>Relative date labels for agenda rows, independent of calendar ordering.</summary>
public static class AgendaDueStatus
{
    public static (string Label, bool IsOverdue) ForDate(DateTimeOffset dueAt, DateTimeOffset localNow)
    {
        // The UTC date is the user's chosen calendar date, even on short or long days.
        var days = (dueAt.UtcDateTime.Date - localNow.Date).Days;
        return days switch
        {
            0 => ("Due today", false),
            1 => ("Due tomorrow", false),
            > 1 => ($"Due in {days} days", false),
            -1 => ("Overdue by 1 day", true),
            _ => ($"Overdue by {-days} days", true)
        };
    }

    public static string Format(DateTimeOffset? dueAt, DateTimeOffset now, bool inactive)
    {
        if (dueAt is null || inactive) return "";
        var remaining = dueAt.Value - now;
        var duration = remaining.Duration();
        if (duration.TotalMinutes < 1) return remaining < TimeSpan.Zero ? "Overdue by less than a minute" : "Due in less than a minute";
        var amount = duration.TotalDays >= 1
            ? $"{(int)duration.TotalDays}d {duration.Hours}h"
            : duration.TotalHours >= 1 ? $"{duration.Hours}h {duration.Minutes}m" : $"{duration.Minutes}m";
        return (remaining < TimeSpan.Zero ? "Overdue by " : "Due in ") + amount;
    }
}
