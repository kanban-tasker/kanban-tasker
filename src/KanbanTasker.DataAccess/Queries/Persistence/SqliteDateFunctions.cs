namespace KanbanTasker.DataAccess.Queries;

public static class SqliteDateFunctions
{
    public static long? UtcTicks(DateTimeOffset? value) =>
        throw new InvalidOperationException("This function must only be evaluated by SQLite.");
}
