using System.Diagnostics;

namespace KanbanTasker.Api.Diagnostics;

internal static class SafePostgresOperation
{
    private static readonly (string Identifier, string Category)[] Categories =
    [
        ("rate_acquire", "rate-limit"),
        ("billing_read", "billing-cache"),
        ("BillingReadCacheEntries", "billing-cache"),
        ("BillingCacheGenerations", "billing-generation"),
        ("BillingCacheMutations", "billing-generation"),
        ("IdentityTokenCacheEntries", "identity-cache"),
        ("UserSessions", "session"),
        ("UserIdentities", "identity"),
        ("WorkspaceMembers", "workspace-membership"),
        ("Workspaces", "workspace"),
        ("UserProfiles", "profile"),
        ("Lists", "list")
    ];

    internal static void Annotate(Activity activity)
    {
        var text = activity.GetTagItem("db.query.text") as string
            ?? activity.GetTagItem("db.statement") as string;
        var operation = ResolveOperation(text);
        var category = ResolveCategory(text);

        // Only fixed vocabulary leaves this process. Never export query text,
        // parameters, query hashes, caller-supplied summaries or table names.
        activity.SetTag("db.operation.name", operation);
        activity.SetTag("db.query.summary", $"{operation} {category}");
        activity.SetTag("kanban.db.category", category);
        activity.SetTag("kanban.db.phase", activity.OperationName.StartsWith("CONNECT ", StringComparison.Ordinal)
            ? "physical-connect" : "command");
    }

    private static string ResolveOperation(string? text)
    {
        if (text is null || text.Length > 65536)
            return "CALL";

        var trimmed = text.AsSpan().TrimStart();
        foreach (var verb in new[] { "SELECT", "UPDATE", "INSERT", "DELETE", "BEGIN", "COMMIT", "ROLLBACK", "SAVEPOINT", "RELEASE" })
        {
            if (trimmed.StartsWith(verb, StringComparison.OrdinalIgnoreCase)
                && (trimmed.Length == verb.Length || char.IsWhiteSpace(trimmed[verb.Length]) || trimmed[verb.Length] == ';'))
                return verb;
        }

        return "CALL";
    }

    private static string ResolveCategory(string? text)
    {
        if (text is null || text.Length > 65536)
            return "other";

        foreach (var (identifier, category) in Categories)
        {
            if (text.Contains('"' + identifier + '"', StringComparison.Ordinal)
                || text.Contains("shared_state." + identifier + "(", StringComparison.OrdinalIgnoreCase))
                return category;
        }

        return "other";
    }
}
