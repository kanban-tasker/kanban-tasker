namespace KanbanTasker.DataAccess.Queries;

/// <summary>Account deletion and projection expiry release the retained facet allocation.</summary>
public static class ScheduleFacetBudgetTriggersV1
{
    public static IReadOnlyList<string> Create(string provider)
    {
        if (provider.Contains("SqlServer", StringComparison.OrdinalIgnoreCase))
            return ["""
                CREATE TRIGGER [KanbanScheduleFacetBudgetV1_Delete] ON [ScheduleProjections] AFTER DELETE AS
                BEGIN
                  SET NOCOUNT ON;
                  UPDATE [ScheduleProjectionBudgets]
                  SET [FacetCount] = [FacetCount] - (SELECT COALESCE(SUM([FacetCount]), 0) FROM deleted)
                  WHERE [Name] = 'calendar';
                END;
                """];
        if (provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
            return ["""
                CREATE FUNCTION "KanbanScheduleFacetBudgetV1_Delete"() RETURNS trigger LANGUAGE plpgsql AS $facets$
                BEGIN
                  UPDATE "ScheduleProjectionBudgets" SET "FacetCount" = "FacetCount" - OLD."FacetCount" WHERE "Name" = 'calendar';
                  RETURN NULL;
                END;
                $facets$;
                """, """
                CREATE TRIGGER "KanbanScheduleFacetBudgetV1_Delete" AFTER DELETE ON "ScheduleProjections"
                FOR EACH ROW EXECUTE FUNCTION "KanbanScheduleFacetBudgetV1_Delete"();
                """];
        return ["""
            CREATE TRIGGER "KanbanScheduleFacetBudgetV1_Delete" AFTER DELETE ON "ScheduleProjections"
            BEGIN
              UPDATE "ScheduleProjectionBudgets" SET "FacetCount" = "FacetCount" - OLD."FacetCount" WHERE "Name" = 'calendar';
            END;
            """];
    }

    public static IReadOnlyList<string> Drop(string provider) => provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase)
        ? ["DROP TRIGGER IF EXISTS \"KanbanScheduleFacetBudgetV1_Delete\" ON \"ScheduleProjections\";", "DROP FUNCTION IF EXISTS \"KanbanScheduleFacetBudgetV1_Delete\"();"]
        : ["DROP TRIGGER IF EXISTS \"KanbanScheduleFacetBudgetV1_Delete\";"];
}
