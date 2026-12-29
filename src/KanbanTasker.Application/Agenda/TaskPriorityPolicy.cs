namespace KanbanTasker.Application.Agenda;

public static class TaskPriorityPolicy
{
    public static bool IsHighAttention(string? priority) =>
        string.Equals(priority, "Critical", StringComparison.OrdinalIgnoreCase)
        || string.Equals(priority, "High", StringComparison.OrdinalIgnoreCase);

    public static int Rank(string? priority)
    {
        if (string.Equals(priority, "Critical", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (string.Equals(priority, "High", StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        if (string.Equals(priority, "Medium", StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        if (string.Equals(priority, "Low", StringComparison.OrdinalIgnoreCase))
        {
            return 3;
        }

        return string.Equals(priority, "None", StringComparison.OrdinalIgnoreCase) ? 4 : 5;
    }
}
