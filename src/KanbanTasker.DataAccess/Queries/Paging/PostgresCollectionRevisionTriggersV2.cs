namespace KanbanTasker.DataAccess.Queries;

/// <summary>
/// Immutable PostgreSQL migration protocol. Deduplicates affected scopes per SQL
/// statement, never per transaction. Existing revision values are not reseeded.
/// </summary>
public static class PostgresCollectionRevisionTriggersV2
{
    public static IReadOnlyList<string> Install() =>
        CollectionRevisionTriggersV1.Drop("Npgsql").Concat(CreateDefinitions()).ToArray();

    public static IReadOnlyList<string> RestoreV1() => DropDefinitions()
        .Concat(CollectionRevisionTriggersV1.Create("Npgsql")
            .Where(command => command.StartsWith("CREATE FUNCTION ", StringComparison.Ordinal)
                || command.StartsWith("CREATE TRIGGER ", StringComparison.Ordinal)))
        .ToArray();

    private static IEnumerable<string> CreateDefinitions()
    {
        foreach (var table in CollectionRevisionTriggersV1.Tables)
        {
            foreach (var operation in Operations(table))
            {
                var name = Name(table, operation);
                var rows = operation switch
                {
                    "INSERT" => "SELECT * FROM new_rows",
                    "DELETE" => "SELECT * FROM old_rows",
                    _ => "SELECT * FROM old_rows UNION ALL SELECT * FROM new_rows"
                };
                yield return $$"""
                    CREATE FUNCTION "{{name}}"() RETURNS trigger LANGUAGE plpgsql AS $paging$
                    BEGIN
                      {{Seed(table, operation)}}
                      {{Touch(table, rows)}}
                      {{Cleanup(table, operation)}}
                      RETURN NULL;
                    END;
                    $paging$;
                    """;
                var references = operation switch
                {
                    "INSERT" => "NEW TABLE AS new_rows",
                    "DELETE" => "OLD TABLE AS old_rows",
                    _ => "OLD TABLE AS old_rows NEW TABLE AS new_rows"
                };
                yield return $"CREATE TRIGGER \"{name}\" AFTER {operation} ON \"{table}\" "
                    + $"REFERENCING {references} FOR EACH STATEMENT EXECUTE FUNCTION \"{name}\"();";
            }
        }
    }

    private static IEnumerable<string> DropDefinitions() => CollectionRevisionTriggersV1.Tables
        .SelectMany(table => Operations(table).SelectMany(operation => new[]
        {
            $"DROP TRIGGER IF EXISTS \"{Name(table, operation)}\" ON \"{table}\";",
            $"DROP FUNCTION IF EXISTS \"{Name(table, operation)}\"();"
        }));

    private static string[] Operations(string table) => table == "UserProfiles"
        ? ["INSERT", "DELETE"] : ["INSERT", "UPDATE", "DELETE"];

    private static string Name(string table, string operation) => $"KanbanPagingV2_{table}_{operation}";

    private static string? Root(string table) => table switch
    {
        "UserProfiles" => "account",
        "Workspaces" => "workspace",
        _ => null
    };

    private static string Seed(string table, string operation) => Root(table) is { } root && operation == "INSERT"
        ? $$"""
            INSERT INTO "CollectionRevisions" ("Scope", "Revision")
            SELECT '{{root}}:' || CAST(r."Id" AS text), 0 FROM new_rows r WHERE TRUE
            ON CONFLICT ("Scope") DO NOTHING;
            """ : string.Empty;

    private static string Cleanup(string table, string operation) => Root(table) is { } root && operation == "DELETE"
        ? $$"""
            DELETE FROM "CollectionRevisions" WHERE "Scope" IN (
              SELECT '{{root}}:' || CAST(r."Id" AS text) FROM old_rows r);
            """ : string.Empty;

    private static string Touch(string table, string rows)
    {
        var workspaces = WorkspaceIds(table);
        if (workspaces.Length == 0) return string.Empty;
        var accounts = table switch
        {
            "Workspaces" or "Boards" or "Lists" => """
                UNION SELECT 'account:' || CAST(member."UserProfileId" AS text)
                FROM "WorkspaceMembers" member WHERE member."WorkspaceId" IN (SELECT "WorkspaceId" FROM workspaces)
                """,
            "WorkspaceMembers" => "UNION SELECT 'account:' || CAST(r.\"UserProfileId\" AS text) FROM changed r",
            _ => string.Empty
        };
        return $$"""
            WITH changed AS ({{rows}}), workspaces AS ({{workspaces}}), scopes AS (
              SELECT 'workspace:' || CAST("WorkspaceId" AS text) AS "Scope" FROM workspaces WHERE "WorkspaceId" IS NOT NULL
              {{accounts}}
            )
            UPDATE "CollectionRevisions" revision SET "Revision" = revision."Revision" + 1
            WHERE revision."Scope" IN (SELECT "Scope" FROM scopes);
            """;
    }

    private static string WorkspaceIds(string table) => table switch
    {
        "Workspaces" => "SELECT r.\"Id\" AS \"WorkspaceId\" FROM changed r",
        "WorkspaceMembers" or "Boards" or "Lists" or "Tags" or "AiConversations" =>
            "SELECT r.\"WorkspaceId\" FROM changed r",
        "Tasks" or "Columns" => """
            SELECT board."WorkspaceId" FROM changed r JOIN "Boards" board ON board."Id" = r."BoardId"
            """,
        "TaskAttachments" or "TaskSteps" or "TaskActivityEntries" or "TaskNoteVersions" => ThroughTask("TaskId"),
        "TaskDependencies" => ThroughTask("BlockingTaskId") + " UNION " + ThroughTask("BlockedTaskId"),
        "ListItems" => """
            SELECT list."WorkspaceId" FROM changed r JOIN "Lists" list ON list."Id" = r."ListId"
            """,
        "AiConversationMessages" or "AiConversationExchanges" => """
            SELECT conversation."WorkspaceId" FROM changed r
            JOIN "AiConversations" conversation ON conversation."Id" = r."ConversationId"
            """,
        "AiConversationActions" => """
            SELECT conversation."WorkspaceId" FROM changed r
            JOIN "AiConversationMessages" message ON message."Id" = r."ConversationMessageId"
            JOIN "AiConversations" conversation ON conversation."Id" = message."ConversationId"
            """,
        _ => string.Empty
    };

    private static string ThroughTask(string key) => $$"""
        SELECT board."WorkspaceId" FROM changed r
        JOIN "Tasks" task ON task."Id" = r."{{key}}"
        JOIN "Boards" board ON board."Id" = task."BoardId"
        """;
}
