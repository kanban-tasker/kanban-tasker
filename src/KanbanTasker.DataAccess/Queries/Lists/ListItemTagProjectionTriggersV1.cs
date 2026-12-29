namespace KanbanTasker.DataAccess.Queries;

/// <summary>Immutable migration protocol for replaceable list-item tag memberships.</summary>
public static class ListItemTagProjectionTriggersV1
{
    private const string Prefix = "KanbanListItemTagsV1_";

    public static IReadOnlyList<string> Create(string provider)
    {
        var dialect = new Dialect(provider);
        var statements = new List<string> { Seed(dialect, $"SELECT {dialect.Q("Id")} FROM {dialect.Q("Lists")}") };
        statements.AddRange(dialect.Postgres ? Postgres(dialect)
            : dialect.SqlServer ? SqlServer(dialect) : Sqlite(dialect));
        return statements;
    }

    public static IReadOnlyList<string> Drop(string provider)
    {
        var d = new Dialect(provider);
        if (d.Postgres) return new[] { "Lists", "ListItems" }.SelectMany(table => new[]
        {
            $"DROP TRIGGER IF EXISTS {d.Q(Prefix + table)} ON {d.Q(table)};",
            $"DROP FUNCTION IF EXISTS {d.Q(Prefix + table)}();"
        }).ToArray();
        var names = d.SqlServer ? new[] { "Lists", "ListItems" } : ["ListsInsert", "ListItemsInsert", "ListItemsUpdate"];
        return names.Select(name => $"DROP TRIGGER IF EXISTS {d.Q(Prefix + name)};").ToArray();
    }

    private static string Seed(Dialect d, string lists) => $"""
        INSERT INTO {d.Q("ListItemTagProjectionStates")} ({d.Q("ListId")},{d.Q("Status")},{d.Q("ItemCursor")},
          {d.Q("InvalidationVersion")},{d.Q("CompletedVersion")},{d.Q("WorkflowVersion")},{d.Q("FailureCode")},
          {d.Q("FailureCount")},{d.Q("NextAttemptAt")},{d.Q("LastProcessedAt")})
        SELECT source.{d.Q("Id")},'pending',0,0,-1,1,'',0,'1970-01-01','1970-01-01' FROM ({lists}) source
        WHERE NOT EXISTS (SELECT 1 FROM {d.Q("ListItemTagProjectionStates")} currentState
          WHERE currentState.{d.Q("ListId")}=source.{d.Q("Id")});
        """;

    private static string ChangedRow(Dialect d, string row) =>
        $"SELECT {row}.{d.Q("ListId")} AS {d.Q("ListId")}, {row}.{d.Q("Id")}-1 AS {d.Q("Cursor")}";

    private static string Reset(Dialect d, string affected) => $"""
        UPDATE {d.Q("CollectionRevisions")} SET {d.Q("Revision")}={d.Q("Revision")}
        WHERE {d.Q("Scope")} IN (SELECT {d.Scope("parent." + d.Q("WorkspaceId"))}
          FROM {d.Q("Lists")} parent JOIN ({affected}) changed ON changed.{d.Q("ListId")}=parent.{d.Q("Id")});
        UPDATE {d.Q("ListItemTagProjectionStates")} SET {d.Q("Status")}='pending',
          {d.Q("ItemCursor")}=CASE WHEN {d.Q("ItemCursor")} >
            (SELECT MIN(changed.{d.Q("Cursor")}) FROM ({affected}) changed WHERE changed.{d.Q("ListId")}={d.Q("ListItemTagProjectionStates")}.{d.Q("ListId")})
            THEN (SELECT MIN(changed.{d.Q("Cursor")}) FROM ({affected}) changed WHERE changed.{d.Q("ListId")}={d.Q("ListItemTagProjectionStates")}.{d.Q("ListId")})
            ELSE {d.Q("ItemCursor")} END,
          {d.Q("InvalidationVersion")}={d.Q("InvalidationVersion")}+1,{d.Q("FailureCode")}='',
          {d.Q("FailureCount")}=0,{d.Q("NextAttemptAt")}='1970-01-01'
        WHERE {d.Q("ListId")} IN (SELECT changed.{d.Q("ListId")} FROM ({affected}) changed);
        """;

    private static IEnumerable<string> Postgres(Dialect d)
    {
        yield return $"CREATE FUNCTION {d.Q(Prefix + "Lists")}() RETURNS trigger LANGUAGE plpgsql AS $tags$ BEGIN {Seed(d, "SELECT NEW.\"Id\"")} RETURN NULL; END; $tags$;";
        yield return $"CREATE TRIGGER {d.Q(Prefix + "Lists")} AFTER INSERT ON {d.Q("Lists")} FOR EACH ROW EXECUTE FUNCTION {d.Q(Prefix + "Lists")}();";
        var insert = Reset(d, ChangedRow(d, "NEW"));
        var update = Reset(d, ChangedRow(d, "NEW") + " UNION ALL " + ChangedRow(d, "OLD"));
        yield return $"""
            CREATE FUNCTION {d.Q(Prefix + "ListItems")}() RETURNS trigger LANGUAGE plpgsql AS $tags$
            BEGIN
              IF TG_OP='INSERT' THEN {insert}
              ELSIF NEW."Tags" IS DISTINCT FROM OLD."Tags" OR NEW."ListId" IS DISTINCT FROM OLD."ListId" THEN {update}
              END IF;
              RETURN NULL;
            END; $tags$;
            """;
        yield return $"CREATE TRIGGER {d.Q(Prefix + "ListItems")} AFTER INSERT OR UPDATE ON {d.Q("ListItems")} FOR EACH ROW EXECUTE FUNCTION {d.Q(Prefix + "ListItems")}();";
    }

    private static IEnumerable<string> Sqlite(Dialect d)
    {
        yield return $"CREATE TRIGGER {d.Q(Prefix + "ListsInsert")} AFTER INSERT ON {d.Q("Lists")} BEGIN {Seed(d, "SELECT NEW.\"Id\"")} END;";
        yield return $"CREATE TRIGGER {d.Q(Prefix + "ListItemsInsert")} AFTER INSERT ON {d.Q("ListItems")} BEGIN {Reset(d, ChangedRow(d, "NEW"))} END;";
        yield return $"""
            CREATE TRIGGER {d.Q(Prefix + "ListItemsUpdate")} AFTER UPDATE ON {d.Q("ListItems")}
            WHEN NEW."Tags" IS NOT OLD."Tags" OR NEW."ListId" IS NOT OLD."ListId"
            BEGIN {Reset(d, ChangedRow(d, "NEW") + " UNION ALL " + ChangedRow(d, "OLD"))} END;
            """;
    }

    private static IEnumerable<string> SqlServer(Dialect d)
    {
        yield return $"CREATE TRIGGER {d.Q(Prefix + "Lists")} ON [Lists] AFTER INSERT AS BEGIN SET NOCOUNT ON; {Seed(d, "SELECT [Id] FROM inserted")} END;";
        const string changed = "FROM inserted nextRow LEFT JOIN deleted prior ON prior.[Id]=nextRow.[Id] WHERE (prior.[Id] IS NULL OR prior.[ListId]<>nextRow.[ListId] OR CONVERT(varbinary(max),prior.[Tags])<>CONVERT(varbinary(max),nextRow.[Tags]))";
        var affected = $"SELECT nextRow.[ListId], nextRow.[Id]-1 AS [Cursor] {changed} UNION ALL SELECT prior.[ListId],prior.[Id]-1 AS [Cursor] {changed} AND prior.[Id] IS NOT NULL";
        yield return $"CREATE TRIGGER {d.Q(Prefix + "ListItems")} ON [ListItems] AFTER INSERT, UPDATE AS BEGIN SET NOCOUNT ON; {Reset(d, affected)} END;";
    }

    private sealed class Dialect(string provider)
    {
        public bool Postgres { get; } = provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase);
        public bool SqlServer { get; } = provider.Contains("SqlServer", StringComparison.OrdinalIgnoreCase);
        public string Q(string name) => SqlServer ? $"[{name}]" : $"\"{name}\"";
        public string Scope(string id) => SqlServer ? $"CONCAT('workspace:',CAST({id} AS varchar(20)))" : $"'workspace:' || CAST({id} AS TEXT)";
    }
}
