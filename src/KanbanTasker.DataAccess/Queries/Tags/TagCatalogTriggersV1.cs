namespace KanbanTasker.DataAccess.Queries;

/// <summary>Immutable migration protocol; source changes invalidate only the required scan suffix.</summary>
public static class TagCatalogTriggersV1
{
    public static IReadOnlyList<string> Tables { get; } = ["Workspaces", "Tasks", "ListItems", "Boards", "Lists", "Tags"];

    public static IReadOnlyList<string> Create(string provider)
    {
        var dialect = new Dialect(provider);
        var commands = new List<string> { Seed(dialect, $"SELECT {dialect.Q("Id")} FROM {dialect.Q("Workspaces")}") };
        foreach (var table in Tables)
            commands.AddRange(dialect.Postgres ? CreatePostgres(dialect, table)
                : dialect.SqlServer ? CreateSqlServer(dialect, table) : CreateSqlite(dialect, table));
        return commands;
    }

    public static IReadOnlyList<string> Drop(string provider)
    {
        var d = new Dialect(provider);
        return Tables.SelectMany(table => d.Postgres
            ? new[] { $"DROP TRIGGER IF EXISTS {d.Q(Name(table))} ON {d.Q(table)};", $"DROP FUNCTION IF EXISTS {d.Q(Name(table))}();" }
            : d.SqlServer ? new[] { $"DROP TRIGGER IF EXISTS {d.Q(Name(table))};" }
            : new[] { "INSERT", "UPDATE", "DELETE" }.Select(operation => $"DROP TRIGGER IF EXISTS {d.Q(Name(table) + operation)};")).ToArray();
    }

    private static string Name(string table) => "KanbanTagCatalogV1_" + table;

    private static string Seed(Dialect d, string workspaces) => $"""
        INSERT INTO {d.Q("TagCatalogStates")} ({d.Q("WorkspaceId")},{d.Q("Status")},{d.Q("TaskCursor")},{d.Q("ItemCursor")},
          {d.Q("TasksComplete")},{d.Q("ItemsComplete")},{d.Q("FailureCode")},{d.Q("WorkflowVersion")},{d.Q("LastProcessedAt")},
          {d.Q("InvalidationVersion")},{d.Q("FailureCount")},{d.Q("NextAttemptAt")})
        SELECT incoming.{d.Q("Id")},'pending',0,0,{d.False},{d.False},'',1,'1970-01-01',0,0,'1970-01-01' FROM ({workspaces}) incoming
        WHERE NOT EXISTS (SELECT 1 FROM {d.Q("TagCatalogStates")} state WHERE state.{d.Q("WorkspaceId")}=incoming.{d.Q("Id")});
        """;

    private static IEnumerable<string> CreatePostgres(Dialect d, string table)
    {
        var body = table == "Workspaces" ? Seed(d, $"SELECT NEW.{d.Q("Id")}")
            : Reset(d, table, Affected(d, table, table == "Tags" ? "OLD" : "NEW"));
        var condition = table is "Tasks" or "ListItems"
            ? $"IF TG_OP='UPDATE' AND NEW.{d.Q("Tags")} IS NOT DISTINCT FROM OLD.{d.Q("Tags")} AND NEW.{d.Q(table == "Tasks" ? "BoardId" : "ListId")} IS NOT DISTINCT FROM OLD.{d.Q(table == "Tasks" ? "BoardId" : "ListId")} THEN RETURN NULL; END IF;"
            : table == "Tags" ? $"IF TG_OP='UPDATE' AND NEW.{d.Q("Name")} IS NOT DISTINCT FROM OLD.{d.Q("Name")} AND NEW.{d.Q("NormalizedName")} IS NOT DISTINCT FROM OLD.{d.Q("NormalizedName")} AND NEW.{d.Q("WorkspaceId")} IS NOT DISTINCT FROM OLD.{d.Q("WorkspaceId")} THEN RETURN NULL; END IF;"
            : table is "Boards" or "Lists"
                ? $"IF NEW.{d.Q("WorkspaceId")} IS NOT DISTINCT FROM OLD.{d.Q("WorkspaceId")} THEN RETURN NULL; END IF;" : "";
        yield return $"CREATE FUNCTION {d.Q(Name(table))}() RETURNS trigger LANGUAGE plpgsql AS $tags$ BEGIN {condition} {body} RETURN NULL; END; $tags$;";
        var operations = table == "Workspaces" ? "INSERT" : table == "Tags" ? "DELETE OR UPDATE" : table is "Boards" or "Lists" ? "UPDATE" : "INSERT OR UPDATE";
        yield return $"CREATE TRIGGER {d.Q(Name(table))} AFTER {operations} ON {d.Q(table)} FOR EACH ROW EXECUTE FUNCTION {d.Q(Name(table))}();";
    }

    private static IEnumerable<string> CreateSqlite(Dialect d, string table)
    {
        var operations = table == "Workspaces" ? new[] { "INSERT" } : table == "Tags" ? ["DELETE", "UPDATE"]
            : table is "Boards" or "Lists" ? ["UPDATE"] : ["INSERT", "UPDATE"];
        foreach (var operation in operations)
        {
            var when = operation != "UPDATE" ? "" : table == "Tags"
                ? $"WHEN NEW.{d.Q("Name")} IS NOT OLD.{d.Q("Name")} OR NEW.{d.Q("NormalizedName")} IS NOT OLD.{d.Q("NormalizedName")} OR NEW.{d.Q("WorkspaceId")} IS NOT OLD.{d.Q("WorkspaceId")}"
                : table is "Boards" or "Lists"
                ? $"WHEN NEW.{d.Q("WorkspaceId")} IS NOT OLD.{d.Q("WorkspaceId")}"
                : $"WHEN NEW.{d.Q("Tags")} IS NOT OLD.{d.Q("Tags")} OR NEW.{d.Q(table == "Tasks" ? "BoardId" : "ListId")} IS NOT OLD.{d.Q(table == "Tasks" ? "BoardId" : "ListId")}";
            var body = table == "Workspaces" ? Seed(d, $"SELECT NEW.{d.Q("Id")}")
                : Reset(d, table, Affected(d, table, table == "Tags" ? "OLD" : "NEW"));
            yield return $"CREATE TRIGGER {d.Q(Name(table) + operation)} AFTER {operation} ON {d.Q(table)} {when} BEGIN {body} END;";
        }
    }

    private static IEnumerable<string> CreateSqlServer(Dialect d, string table)
    {
        if (table == "Workspaces")
        {
            yield return $"CREATE TRIGGER {d.Q(Name(table))} ON {d.Q(table)} AFTER INSERT AS BEGIN SET NOCOUNT ON; {Seed(d, "SELECT [Id] FROM inserted")} END;";
            yield break;
        }
        var operations = table == "Tags" ? "DELETE, UPDATE" : table is "Boards" or "Lists" ? "UPDATE" : "INSERT, UPDATE";
        var source = table == "Tags" ? "deleted" : "inserted";
        var predicate = table == "Tags"
            ? "WHERE NOT EXISTS (SELECT 1 FROM inserted nextRow WHERE nextRow.[Id]=currentRow.[Id] AND CONVERT(varbinary(max),nextRow.[Name])=CONVERT(varbinary(max),currentRow.[Name]) AND CONVERT(varbinary(max),nextRow.[NormalizedName])=CONVERT(varbinary(max),currentRow.[NormalizedName]) AND (nextRow.[WorkspaceId]=currentRow.[WorkspaceId] OR nextRow.[WorkspaceId] IS NULL AND currentRow.[WorkspaceId] IS NULL))"
            : table is "Boards" or "Lists"
            ? "WHERE NOT EXISTS (SELECT 1 FROM deleted prior WHERE prior.[Id]=currentRow.[Id] AND (prior.[WorkspaceId]=currentRow.[WorkspaceId] OR prior.[WorkspaceId] IS NULL AND currentRow.[WorkspaceId] IS NULL))"
            : table is "Tasks" or "ListItems"
                ? $"WHERE NOT EXISTS (SELECT 1 FROM deleted prior WHERE prior.[Id]=currentRow.[Id] AND prior.[{(table == "Tasks" ? "BoardId" : "ListId")}] = currentRow.[{(table == "Tasks" ? "BoardId" : "ListId")}] AND CONVERT(varbinary(max),prior.[Tags])=CONVERT(varbinary(max),currentRow.[Tags]))" : "";
        var rows = $"SELECT currentRow.* FROM {source} currentRow {predicate}";
        var affected = $"SELECT work.[WorkspaceId], MIN(work.[Cursor]) AS [Cursor] FROM ({rows}) changed CROSS APPLY ({Affected(d, table, "changed")}) work GROUP BY work.[WorkspaceId]";
        yield return $"CREATE TRIGGER {d.Q(Name(table))} ON {d.Q(table)} AFTER {operations} AS BEGIN SET NOCOUNT ON; {Reset(d, table, affected)} END;";
    }

    private static string Affected(Dialect d, string table, string row)
    {
        string Field(string name) => row + "." + d.Q(name);
        return table switch
        {
            "Tasks" => $"SELECT b.{d.Q("WorkspaceId")}, {Field("Id")}-1 AS {d.Q("Cursor")} FROM {d.Q("Boards")} b WHERE b.{d.Q("Id")}={Field("BoardId")}",
            "ListItems" => $"SELECT l.{d.Q("WorkspaceId")}, {Field("Id")}-1 AS {d.Q("Cursor")} FROM {d.Q("Lists")} l WHERE l.{d.Q("Id")}={Field("ListId")}",
            _ => $"SELECT {Field("WorkspaceId")}, 0 AS {d.Q("Cursor")}"
        };
    }

    private static string Reset(Dialect d, string table, string affected)
    {
        var task = table is "Tasks" or "Boards" or "Tags";
        var item = table is "ListItems" or "Lists" or "Tags";
        var assignments = new List<string>
        {
            $"{d.Q("Status")}='pending'", $"{d.Q("FailureCode")}=''", $"{d.Q("FailureCount")}=0",
            $"{d.Q("NextAttemptAt")}='1970-01-01'", $"{d.Q("InvalidationVersion")}={d.Q("InvalidationVersion")}+1"
        };
        if (task) assignments.AddRange(ResetCursor(d, "TaskCursor", "TasksComplete", affected));
        if (item) assignments.AddRange(ResetCursor(d, "ItemCursor", "ItemsComplete", affected));
        // Source/catalog writers already use profile locks. Acquire the common revision
        // before catalog state even when the provider chooses another trigger order.
        return $"""
            UPDATE {d.Q("CollectionRevisions")} SET {d.Q("Revision")}={d.Q("Revision")}
            WHERE {d.Q("Scope")} IN (SELECT {d.Scope("affected." + d.Q("WorkspaceId"))} FROM ({affected}) affected);
            UPDATE {d.Q("TagCatalogStates")} SET {string.Join(',', assignments)}
            WHERE {d.Q("WorkspaceId")} IN (SELECT affected.{d.Q("WorkspaceId")} FROM ({affected}) affected);
            """;
    }

    private static string[] ResetCursor(Dialect d, string cursor, string completed, string affected)
    {
        var minimum = $"(SELECT MIN(changed.{d.Q("Cursor")}) FROM ({affected}) changed WHERE changed.{d.Q("WorkspaceId")}={d.Q("TagCatalogStates")}.{d.Q("WorkspaceId")})";
        return [$"{d.Q(completed)}={d.False}", $"{d.Q(cursor)}=CASE WHEN {d.Q(cursor)}>{minimum} THEN {minimum} ELSE {d.Q(cursor)} END"];
    }

    private sealed class Dialect(string provider)
    {
        public bool Postgres { get; } = provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase);
        public bool SqlServer { get; } = provider.Contains("SqlServer", StringComparison.OrdinalIgnoreCase);
        public string False => Postgres ? "FALSE" : "0";
        public string Q(string name) => SqlServer ? $"[{name}]" : $"\"{name}\"";
        public string Scope(string id) => SqlServer ? $"CONCAT('workspace:',CAST({id} AS varchar(20)))" : $"'workspace:' || CAST({id} AS TEXT)";
    }
}
