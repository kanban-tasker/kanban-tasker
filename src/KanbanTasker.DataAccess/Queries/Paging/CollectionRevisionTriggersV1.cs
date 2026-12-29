namespace KanbanTasker.DataAccess.Queries;

/// <summary>
/// Immutable migration protocol. Triggers fence tracked, bulk and raw writes in their own transaction.
/// Future changes must use a new protocol class and an additive migration.
/// </summary>
public static class CollectionRevisionTriggersV1
{
    public static IReadOnlyList<string> Tables { get; } =
    [
        "UserProfiles", "Workspaces", "WorkspaceMembers", "Boards", "Lists", "ListItems", "Tasks", "Columns",
        "TaskAttachments", "TaskSteps", "TaskActivityEntries", "TaskNoteVersions", "TaskDependencies", "Tags",
        "AiConversations", "AiConversationMessages", "AiConversationActions", "AiConversationExchanges"
    ];

    public static IReadOnlyList<string> Create(string provider)
    {
        var dialect = new Dialect(provider);
        var commands = new List<string>
        {
            $"INSERT INTO {dialect.Q("CollectionRevisions")} ({dialect.Q("Scope")}, {dialect.Q("Revision")}) SELECT {dialect.Scope("account", dialect.Q("Id"))}, 0 FROM {dialect.Q("UserProfiles")};",
            $"INSERT INTO {dialect.Q("CollectionRevisions")} ({dialect.Q("Scope")}, {dialect.Q("Revision")}) SELECT {dialect.Scope("workspace", dialect.Q("Id"))}, 0 FROM {dialect.Q("Workspaces")};"
        };
        foreach (var table in Tables)
        {
            commands.AddRange(dialect.IsPostgres ? Postgres(dialect, table) : dialect.IsSqlServer ? SqlServer(dialect, table) : Sqlite(dialect, table));
        }

        return commands;
    }

    public static IReadOnlyList<string> Drop(string provider)
    {
        var d = new Dialect(provider);
        return Tables.SelectMany(table => d.IsPostgres
            ? new[] { $"DROP TRIGGER IF EXISTS {d.Q(Name(table))} ON {d.Q(table)};", $"DROP FUNCTION IF EXISTS {d.Q(Name(table))}();" }
            : d.IsSqlServer
                ? new[] { $"DROP TRIGGER IF EXISTS {d.Q(Name(table))};" }
                : new[] { "INSERT", "UPDATE", "DELETE" }.Select(operation => $"DROP TRIGGER IF EXISTS {d.Q(Name(table) + "_" + operation)};").ToArray()).ToArray();
    }

    private static string Name(string table) => "KanbanPagingV1_" + table;

    private static IEnumerable<string> Postgres(Dialect d, string table)
    {
        var oldWrite = Touch(d, table, "OLD");
        var newWrite = Touch(d, table, "NEW");
        var seed = Seed(d, table, "NEW");
        var cleanup = Cleanup(d, table, "OLD");
        yield return $"""
            CREATE FUNCTION {d.Q(Name(table))}() RETURNS trigger LANGUAGE plpgsql AS $paging$
            BEGIN
              IF TG_OP = 'INSERT' THEN
                {seed}
                {newWrite}
              ELSIF TG_OP = 'UPDATE' THEN
                {oldWrite}
                {newWrite}
              ELSE
                {oldWrite}
                {cleanup}
              END IF;
              RETURN NULL;
            END;
            $paging$;
            """;
        var operations = table == "UserProfiles" ? "INSERT OR DELETE" : "INSERT OR UPDATE OR DELETE";
        yield return $"CREATE TRIGGER {d.Q(Name(table))} AFTER {operations} ON {d.Q(table)} FOR EACH ROW EXECUTE FUNCTION {d.Q(Name(table))}();";
    }

    private static IEnumerable<string> Sqlite(Dialect d, string table)
    {
        foreach (var operation in new[] { "INSERT", "UPDATE", "DELETE" })
        {
            if (table == "UserProfiles" && operation == "UPDATE") continue;
            var body = operation switch
            {
                "INSERT" => Seed(d, table, "NEW") + Touch(d, table, "NEW"),
                "UPDATE" => Touch(d, table, "OLD") + Touch(d, table, "NEW"),
                _ => Touch(d, table, "OLD") + Cleanup(d, table, "OLD")
            };
            if (string.IsNullOrWhiteSpace(body)) body = "SELECT 1;";
            yield return $"CREATE TRIGGER {d.Q(Name(table) + "_" + operation)} AFTER {operation} ON {d.Q(table)} BEGIN {body} END;";
        }
    }

    private static IEnumerable<string> SqlServer(Dialect d, string table)
    {
        var operations = table == "UserProfiles" ? "INSERT, DELETE" : "INSERT, UPDATE, DELETE";
        var scopes = Scopes(d, table, "r");
        var touch = scopes.Length == 0 ? string.Empty : $"""
            UPDATE revision SET {d.Q("Revision")} = revision.{d.Q("Revision")} + 1
            FROM {d.Q("CollectionRevisions")} revision
            WHERE revision.{d.Q("Scope")} IN (
              SELECT affected.{d.Q("Scope")} FROM (SELECT * FROM inserted UNION ALL SELECT * FROM deleted) r
              CROSS APPLY ({scopes}) affected
            );
            """;
        var root = RootScope(table);
        var seed = root is null ? string.Empty : $"""
            INSERT INTO {d.Q("CollectionRevisions")} ({d.Q("Scope")}, {d.Q("Revision")})
            SELECT {d.Scope(root, "i." + d.Q("Id"))}, 0 FROM inserted i
            WHERE NOT EXISTS (SELECT 1 FROM {d.Q("CollectionRevisions")} revision WITH (UPDLOCK, HOLDLOCK)
              WHERE revision.{d.Q("Scope")} = {d.Scope(root, "i." + d.Q("Id"))});
            DELETE FROM {d.Q("CollectionRevisions")} WHERE {d.Q("Scope")} IN (
              SELECT {d.Scope(root, "d." + d.Q("Id"))} FROM deleted d
              WHERE NOT EXISTS (SELECT 1 FROM inserted i WHERE i.{d.Q("Id")} = d.{d.Q("Id")}));
            """;
        yield return $"CREATE TRIGGER {d.Q(Name(table))} ON {d.Q(table)} AFTER {operations} AS BEGIN SET NOCOUNT ON; {seed} {touch} END;";
    }

    private static string Touch(Dialect d, string table, string row)
    {
        var query = Scopes(d, table, row);
        return query.Length == 0 ? string.Empty : $"UPDATE {d.Q("CollectionRevisions")} SET {d.Q("Revision")} = {d.Q("Revision")} + 1 WHERE {d.Q("Scope")} IN ({query});";
    }

    private static string Seed(Dialect d, string table, string row)
    {
        var scope = RootScope(table);
        return scope is null ? string.Empty :
            $"INSERT INTO {d.Q("CollectionRevisions")} ({d.Q("Scope")}, {d.Q("Revision")}) VALUES ({d.Scope(scope, row + "." + d.Q("Id"))}, 0) ON CONFLICT ({d.Q("Scope")}) DO NOTHING;";
    }

    private static string Cleanup(Dialect d, string table, string row)
    {
        var scope = RootScope(table);
        return scope is null ? string.Empty :
            $"DELETE FROM {d.Q("CollectionRevisions")} WHERE {d.Q("Scope")} = {d.Scope(scope, row + "." + d.Q("Id"))};";
    }

    private static string? RootScope(string table) => table switch
    {
        "UserProfiles" => "account",
        "Workspaces" => "workspace",
        _ => null
    };

    private static string Scopes(Dialect d, string table, string row)
    {
        var workspaceIds = WorkspaceIds(d, table, row);
        var scopes = new List<string>();
        if (workspaceIds.Length != 0)
        {
            scopes.Add($"SELECT {d.Scope("workspace", "w." + d.Q("WorkspaceId"))} AS {d.Q("Scope")} FROM ({workspaceIds}) w WHERE w.{d.Q("WorkspaceId")} IS NOT NULL");
            if (table is "Workspaces" or "Boards" or "Lists")
            {
                scopes.Add($"SELECT {d.Scope("account", "m." + d.Q("UserProfileId"))} AS {d.Q("Scope")} FROM {d.Q("WorkspaceMembers")} m WHERE m.{d.Q("WorkspaceId")} IN ({workspaceIds})");
            }
        }

        if (table == "WorkspaceMembers")
        {
            scopes.Add($"SELECT {d.Scope("account", row + "." + d.Q("UserProfileId"))} AS {d.Q("Scope")}");
        }

        return string.Join(" UNION ", scopes);
    }

    private static string WorkspaceIds(Dialect d, string table, string row)
    {
        string Field(string name) => row + "." + d.Q(name);
        string Direct(string name) => $"SELECT {Field(name)} AS {d.Q("WorkspaceId")}";
        string ThroughBoard(string key) => $"SELECT b.{d.Q("WorkspaceId")} FROM {d.Q("Boards")} b WHERE b.{d.Q("Id")} = {Field(key)}";
        string ThroughTask(string key) => $"SELECT b.{d.Q("WorkspaceId")} FROM {d.Q("Tasks")} t JOIN {d.Q("Boards")} b ON b.{d.Q("Id")} = t.{d.Q("BoardId")} WHERE t.{d.Q("Id")} = {Field(key)}";
        string ThroughConversation(string key) => $"SELECT c.{d.Q("WorkspaceId")} FROM {d.Q("AiConversations")} c WHERE c.{d.Q("Id")} = {Field(key)}";
        return table switch
        {
            "Workspaces" => Direct("Id"),
            "WorkspaceMembers" or "Boards" or "Lists" or "Tags" or "AiConversations" => Direct("WorkspaceId"),
            "Tasks" or "Columns" => ThroughBoard("BoardId"),
            "TaskAttachments" or "TaskSteps" or "TaskActivityEntries" or "TaskNoteVersions" => ThroughTask("TaskId"),
            "TaskDependencies" => ThroughTask("BlockingTaskId") + " UNION " + ThroughTask("BlockedTaskId"),
            "ListItems" => $"SELECT l.{d.Q("WorkspaceId")} FROM {d.Q("Lists")} l WHERE l.{d.Q("Id")} = {Field("ListId")}",
            "AiConversationMessages" or "AiConversationExchanges" => ThroughConversation("ConversationId"),
            "AiConversationActions" => $"SELECT c.{d.Q("WorkspaceId")} FROM {d.Q("AiConversationMessages")} m JOIN {d.Q("AiConversations")} c ON c.{d.Q("Id")} = m.{d.Q("ConversationId")} WHERE m.{d.Q("Id")} = {Field("ConversationMessageId")}",
            _ => string.Empty
        };
    }

    private sealed class Dialect(string provider)
    {
        public bool IsPostgres { get; } = provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase);
        public bool IsSqlServer { get; } = provider.Contains("SqlServer", StringComparison.OrdinalIgnoreCase);

        public string Q(string identifier) => IsSqlServer ? $"[{identifier}]" : $"\"{identifier}\"";

        public string Scope(string prefix, string expression) => IsSqlServer
            ? $"CONCAT('{prefix}:', CAST({expression} AS varchar(20)))"
            : $"'{prefix}:' || CAST({expression} AS TEXT)";
    }
}
