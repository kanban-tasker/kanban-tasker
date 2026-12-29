namespace KanbanTasker.DataAccess.Queries;

public static class DateTimeOffsetRange
{
    public static bool HasBounds(DateTimeOffset? from, DateTimeOffset? to) =>
        from.HasValue || to.HasValue;

    public static bool ContainsNullable(
        DateTimeOffset? value,
        DateTimeOffset? from,
        DateTimeOffset? to)
    {
        if (!value.HasValue)
        {
            return true;
        }

        var instant = value.Value.ToUniversalTime();
        return (!from.HasValue || instant >= from.Value.ToUniversalTime()) &&
               (!to.HasValue || instant <= to.Value.ToUniversalTime());
    }
}
