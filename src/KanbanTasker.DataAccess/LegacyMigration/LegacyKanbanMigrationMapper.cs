using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.DataAccess.LegacyMigration;

internal static class LegacyKanbanMigrationMapper
{
    public static BoardEntity ToBoardEntity(this LegacyBoard board, string name) => new()
    {
        Name = name,
        Notes = board.Notes?.Trim() ?? string.Empty,
        CreatedAt = DateTimeOffset.Now
    };

    public static ColumnEntity ToColumnEntity(this LegacyColumn column, int boardId, string name, int position) => new()
    {
        BoardId = boardId,
        ColumnName = name,
        Position = position,
        MaxTaskLimit = Math.Max(0, column.MaxTaskLimit),
        Width = 260,
        ColorHex = string.Empty,
        IsArchive = name.Contains("Archive", StringComparison.OrdinalIgnoreCase),
        IsCompleted = IsCompletedColumn(name),
        IsFuture = name.Contains("Future", StringComparison.OrdinalIgnoreCase)
    };

    public static TaskEntity ToTaskEntity(this LegacyTask task, int boardId, string category, int columnIndex) => new()
    {
        BoardId = boardId,
        CreatedAt = ParseDateTimeOffset(task.DateCreated) ?? DateTimeOffset.Now,
        UpdatedAt = ParseDateTimeOffset(task.DateCreated) ?? DateTimeOffset.Now,
        StartAt = ParseDateTimeOffset(task.StartDate),
        DueAt = BuildDueAt(task.DueDate, task.TimeDue),
        EndAt = ParseDateTimeOffset(task.FinishDate),
        FinishedAt = ParseDateTimeOffset(task.FinishDate),
        ReminderOffsetMinutes = ToReminderOffset(task.ReminderTime),
        Title = NormalizeRequired(task.Title, "Untitled task", 240),
        Description = BuildDescription(task),
        Category = category,
        PositionKey = (Math.Max(0, columnIndex) + 1L) * TaskOrdering.PositionKeyStep,
        ColorKey = NormalizePriority(task.ColorKey),
        Tags = task.Tags ?? string.Empty,
        IsArchived = false,
        IsTitleCollapsed = false,
        RecurrenceKind = "None",
        RecurrenceBehavior = "RegenerateOnComplete",
        RecurrenceInterval = 1,
        RecurrenceTargetColumn = string.Empty
    };

    public static DateTimeOffset? ParseDateTimeOffset(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return DateTimeOffset.TryParse(value, out var parsed)
            ? parsed
            : null;
    }

    private static DateTimeOffset? BuildDueAt(string dueDate, string timeDue)
    {
        var date = ParseDateTimeOffset(dueDate);
        if (date == null)
        {
            return null;
        }

        if (TimeSpan.TryParse(timeDue, out var time))
        {
            return new DateTimeOffset(date.Value.Year, date.Value.Month, date.Value.Day, time.Hours, time.Minutes, time.Seconds, date.Value.Offset);
        }

        if (DateTimeOffset.TryParse(timeDue, out var timeAsDate))
        {
            return new DateTimeOffset(date.Value.Year, date.Value.Month, date.Value.Day, timeAsDate.Hour, timeAsDate.Minute, timeAsDate.Second, date.Value.Offset);
        }

        return date;
    }

    private static string BuildDescription(LegacyTask task)
    {
        var description = task.Description ?? string.Empty;
        var legacyValues = new List<string>();

        AddUnparsedDate(legacyValues, "Created", task.DateCreated);
        AddUnparsedDate(legacyValues, "Due", task.DueDate);
        AddUnparsedDate(legacyValues, "Start", task.StartDate);
        AddUnparsedDate(legacyValues, "Finish", task.FinishDate);
        if (!string.IsNullOrWhiteSpace(task.TimeDue) &&
            !TimeSpan.TryParse(task.TimeDue, out _) &&
            !DateTimeOffset.TryParse(task.TimeDue, out _))
        {
            legacyValues.Add($"Time due: {task.TimeDue}");
        }

        if (legacyValues.Count == 0)
        {
            return description;
        }

        var legacySchedule = "Legacy schedule: " + string.Join("; ", legacyValues);
        return string.IsNullOrWhiteSpace(description)
            ? legacySchedule
            : $"{description}{Environment.NewLine}{Environment.NewLine}{legacySchedule}";
    }

    private static void AddUnparsedDate(List<string> values, string label, string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && ParseDateTimeOffset(value) == null)
        {
            values.Add($"{label}: {value}");
        }
    }

    private static int ToReminderOffset(string reminderTime) =>
        reminderTime switch
        {
            "At Time of Due Date" => 0,
            "5 Minutes Before" => 5,
            "10 Minutes Before" => 10,
            "15 Minutes Before" => 15,
            "1 Hour Before" => 60,
            "2 Hours Before" => 120,
            "1 Day Before" => 1440,
            "2 Days Before" => 2880,
            _ => -1
        };

    private static string NormalizePriority(string colorKey) =>
        string.IsNullOrWhiteSpace(colorKey) ? "None" : colorKey.Trim();

    private static string NormalizeRequired(string value, string fallback, int maxLength)
    {
        var normalized = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        return normalized.Length > maxLength ? normalized[..maxLength] : normalized;
    }

    private static bool IsCompletedColumn(string name) =>
        name.Contains("Completed", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Closed", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Done", StringComparison.OrdinalIgnoreCase);
}
