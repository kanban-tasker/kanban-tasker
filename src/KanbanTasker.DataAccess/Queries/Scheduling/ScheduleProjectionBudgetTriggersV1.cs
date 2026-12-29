namespace KanbanTasker.DataAccess.Queries;

/// <summary>Deletion, including account cascades, releases exactly the retained projection allocation.</summary>
public static class ScheduleProjectionBudgetTriggersV1
{
    public static IReadOnlyList<string> Create(string provider)
    {
        if (provider.Contains("SqlServer", StringComparison.OrdinalIgnoreCase))
        {
            return ["""
                CREATE TRIGGER [KanbanScheduleBudgetV1_Delete] ON [ScheduleProjections] AFTER DELETE AS
                BEGIN
                  SET NOCOUNT ON;
                  UPDATE [ScheduleProjectionBudgets]
                  SET [OccurrenceCount] = [OccurrenceCount] - (SELECT COALESCE(SUM([ItemCount]), 0) FROM deleted),
                      [PendingCount] = [PendingCount] - (SELECT COUNT(*) FROM deleted WHERE [Status] IN ('queued', 'processing'))
                  WHERE [Name] = 'calendar';
                END;
                """];
        }

        if (provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            return ["""
                CREATE FUNCTION "KanbanScheduleBudgetV1_Delete"() RETURNS trigger LANGUAGE plpgsql AS $schedule$
                BEGIN
                  UPDATE "ScheduleProjectionBudgets"
                  SET "OccurrenceCount" = "OccurrenceCount" - OLD."ItemCount",
                      "PendingCount" = "PendingCount" - CASE WHEN OLD."Status" IN ('queued', 'processing') THEN 1 ELSE 0 END
                  WHERE "Name" = 'calendar';
                  RETURN NULL;
                END;
                $schedule$;
                """, """
                CREATE TRIGGER "KanbanScheduleBudgetV1_Delete" AFTER DELETE ON "ScheduleProjections"
                FOR EACH ROW EXECUTE FUNCTION "KanbanScheduleBudgetV1_Delete"();
                """];
        }

        return ["""
            CREATE TRIGGER "KanbanScheduleBudgetV1_Delete" AFTER DELETE ON "ScheduleProjections"
            BEGIN
              UPDATE "ScheduleProjectionBudgets"
              SET "OccurrenceCount" = "OccurrenceCount" - OLD."ItemCount",
                  "PendingCount" = "PendingCount" - CASE WHEN OLD."Status" IN ('queued', 'processing') THEN 1 ELSE 0 END
              WHERE "Name" = 'calendar';
            END;
            """];
    }

    public static IReadOnlyList<string> Drop(string provider) => provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase)
        ? ["DROP TRIGGER IF EXISTS \"KanbanScheduleBudgetV1_Delete\" ON \"ScheduleProjections\";", "DROP FUNCTION IF EXISTS \"KanbanScheduleBudgetV1_Delete\"();"]
        : ["DROP TRIGGER IF EXISTS \"KanbanScheduleBudgetV1_Delete\";"];
}
