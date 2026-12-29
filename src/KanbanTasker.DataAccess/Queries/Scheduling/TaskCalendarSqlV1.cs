namespace KanbanTasker.DataAccess.Queries;

public static class TaskCalendarSqlV1
{
    public static IReadOnlyList<string> Create(string provider)
    {
        if (provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase)) return ["""
            CREATE FUNCTION kanban_task_calendar_day(due_at timestamptz, start_at timestamptz, end_at timestamptz, zone text)
            RETURNS integer LANGUAGE sql STABLE AS $calendar$
              SELECT CASE WHEN due_at IS NULL THEN NULL ELSE
                to_char(CASE
                  WHEN start_at IS NULL AND end_at IS NULL AND (due_at AT TIME ZONE 'UTC')::time = time '00:00:00'
                    THEN due_at AT TIME ZONE 'UTC'
                  ELSE due_at AT TIME ZONE zone END, 'YYYYMMDD')::integer END;
            $calendar$;
            """];
        if (provider.Contains("SqlServer", StringComparison.OrdinalIgnoreCase)) return ["""
            CREATE FUNCTION [dbo].[kanban_task_calendar_day](@due_at datetimeoffset, @start_at datetimeoffset, @end_at datetimeoffset, @zone nvarchar(128))
            RETURNS int AS
            BEGIN
              IF @due_at IS NULL RETURN NULL;
              DECLARE @local datetimeoffset = @due_at AT TIME ZONE @zone;
              IF @start_at IS NULL AND @end_at IS NULL AND CAST(SWITCHOFFSET(@due_at, '+00:00') AS time) = '00:00:00'
                SET @local = SWITCHOFFSET(@due_at, '+00:00');
              RETURN DATEPART(year, @local) * 10000 + DATEPART(month, @local) * 100 + DATEPART(day, @local);
            END;
            """];
        return [];
    }

    public static IReadOnlyList<string> Drop(string provider) => provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase)
        ? ["DROP FUNCTION IF EXISTS kanban_task_calendar_day(timestamptz, timestamptz, timestamptz, text);"]
        : provider.Contains("SqlServer", StringComparison.OrdinalIgnoreCase)
            ? ["DROP FUNCTION IF EXISTS [dbo].[kanban_task_calendar_day];"]
            : [];
}
