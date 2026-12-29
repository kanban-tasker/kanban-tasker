namespace KanbanTasker.DataAccess.Queries;

public static class TaskDueSortSqlV1
{
    public static IReadOnlyList<string> Create(string provider)
    {
        if (provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase)) return ["""
            CREATE FUNCTION kanban_task_due_sort_ticks(due_at timestamptz, start_at timestamptz, end_at timestamptz, zone text)
            RETURNS bigint LANGUAGE sql STABLE AS $due$
              SELECT CASE WHEN due_at IS NULL THEN NULL ELSE
                (EXTRACT(EPOCH FROM CASE
                  WHEN start_at IS NULL AND end_at IS NULL AND (due_at AT TIME ZONE 'UTC')::time = time '00:00:00'
                    THEN (((due_at AT TIME ZONE 'UTC')::date + interval '1 day' - interval '1 millisecond') AT TIME ZONE zone)
                  ELSE due_at END) * 10000000)::bigint + 621355968000000000 END;
            $due$;
            """];
        if (provider.Contains("SqlServer", StringComparison.OrdinalIgnoreCase)) return ["""
            CREATE FUNCTION [dbo].[kanban_task_due_sort_ticks](@due_at datetimeoffset, @start_at datetimeoffset, @end_at datetimeoffset, @zone nvarchar(128))
            RETURNS bigint AS
            BEGIN
              IF @due_at IS NULL RETURN NULL;
              DECLARE @value datetimeoffset = @due_at;
              IF @start_at IS NULL AND @end_at IS NULL AND CAST(SWITCHOFFSET(@due_at, '+00:00') AS time) = '00:00:00'
              BEGIN
                DECLARE @local_end datetime2 = DATEADD(millisecond, -1, DATEADD(day, 1, CAST(CAST(SWITCHOFFSET(@due_at, '+00:00') AS date) AS datetime2)));
                SET @value = @local_end AT TIME ZONE @zone;
              END;
              DECLARE @utc datetime2 = CAST(SWITCHOFFSET(@value, '+00:00') AS datetime2);
              RETURN DATEDIFF_BIG(day, CAST('0001-01-01' AS date), CAST(@utc AS date)) * 864000000000
                + CAST(DATEPART(hour, @utc) AS bigint) * 36000000000
                + CAST(DATEPART(minute, @utc) AS bigint) * 600000000
                + CAST(DATEPART(second, @utc) AS bigint) * 10000000
                + DATEPART(nanosecond, @utc) / 100;
            END;
            """];
        return [];
    }

    public static IReadOnlyList<string> Drop(string provider) => provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase)
        ? ["DROP FUNCTION IF EXISTS kanban_task_due_sort_ticks(timestamptz, timestamptz, timestamptz, text);"]
        : provider.Contains("SqlServer", StringComparison.OrdinalIgnoreCase)
            ? ["DROP FUNCTION IF EXISTS [dbo].[kanban_task_due_sort_ticks];"]
            : [];
}
