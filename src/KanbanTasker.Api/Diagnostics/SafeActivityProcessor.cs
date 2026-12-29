using System.Diagnostics;
using OpenTelemetry;

namespace KanbanTasker.Api.Diagnostics;

public sealed class SafeActivityProcessor : BaseProcessor<Activity>
{
    private static readonly string[] ProhibitedTags =
    [
        "url.full",
        "url.query",
        "url.path",
        "url.fragment",
        "http.url",
        "http.target",
        "http.request.header.authorization",
        "http.request.header.cookie",
        "http.response.header.set-cookie",
        "user_agent.original",
        "client.address",
        "client.port",
        "server.address",
        "server.port",
        "net.peer.name",
        "net.peer.port",
        "network.local.address",
        "network.local.port",
        "network.peer.address",
        "network.peer.port",
        "enduser.id",
        "db.namespace",
        "db.name",
        "db.collection.name",
        "db.npgsql.connection_id",
        "db.statement",
        "db.query.text",
        "db.connection_string",
        "exception.message",
        "exception.stacktrace"
    ];

    public override void OnEnd(Activity data)
    {
        if (data.Source.Name.StartsWith("Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            SafePostgresOperation.Annotate(data);
            RemovePostgresExceptionDetails(data);
        }

        if (data.Kind == ActivityKind.Client)
        {
            data.SetTag("peer.service", SafeDependencyClassifier.ResolveLogicalName(data));
            data.DisplayName = SafeDependencyClassifier.NormalizeDisplayName(data);
        }

        foreach (var tag in ProhibitedTags)
        {
            data.SetTag(tag, null);
        }

        base.OnEnd(data);
    }

    private static void RemovePostgresExceptionDetails(Activity activity)
    {
        // Npgsql emits runtime exception events independently of the ASP.NET
        // RecordException option. Replace public ref events, not internal tag lists.
        foreach (ref var item in activity.EnumerateEvents())
        {
            var name = item.Name switch
            {
                "exception" => "exception",
                "received-first-response" => "received-first-response",
                _ => "provider-event"
            };
            item = new ActivityEvent(name, item.Timestamp);
        }

        activity.SetStatus(activity.Status);
    }
}

public static class SafeDependencyClassifier
{
    public static string FromUri(Uri? uri)
    {
        var host = uri?.Host ?? string.Empty;
        if (host.Contains("blob.core.windows.net", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return host.Contains("blob", StringComparison.OrdinalIgnoreCase) ? "AzureBlob" : "LocalService";
        }

        if (host.Contains("openai", StringComparison.OrdinalIgnoreCase)) return "OpenAI";
        if (host.Contains("graph.microsoft", StringComparison.OrdinalIgnoreCase)) return "MicrosoftGraph";
        if (host.Contains("login.microsoftonline", StringComparison.OrdinalIgnoreCase)) return "MicrosoftIdentity";
        if (host.Contains("postmarkapp", StringComparison.OrdinalIgnoreCase)) return "Postmark";
        if (host.Contains("apple", StringComparison.OrdinalIgnoreCase)) return "Apple";
        if (host.Contains("push.apple", StringComparison.OrdinalIgnoreCase)) return "APNS";
        if (host.Contains("notify.windows", StringComparison.OrdinalIgnoreCase)) return "WNS";
        return "ExternalService";
    }

    public static string NormalizeDisplayName(Activity activity)
    {
        if (activity.Source.Name.StartsWith("Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            return "CALL PostgreSQL";
        }

        var dependency = ResolveLogicalName(activity);

        var method = activity.GetTagItem("http.request.method")?.ToString() ??
                     activity.GetTagItem("http.method")?.ToString() ??
                     "CALL";
        return $"{method.ToUpperInvariant()} {dependency}";
    }

    public static string ResolveLogicalName(Activity activity)
    {
        if (activity.Source.Name.StartsWith("Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            return "PostgreSQL";
        }

        var existing = activity.GetTagItem("peer.service")?.ToString();
        if (!string.IsNullOrWhiteSpace(existing) &&
            IsAllowlisted(existing))
        {
            return existing;
        }

        var rawUrl = activity.GetTagItem("url.full")?.ToString() ??
                     activity.GetTagItem("http.url")?.ToString();
        return Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri)
            ? FromUri(uri)
            : "ExternalService";
    }

    private static bool IsAllowlisted(string dependency) =>
        dependency is "AzureBlob" or "LocalService" or "OpenAI" or "MicrosoftGraph" or
            "MicrosoftIdentity" or "Postmark" or "Apple" or "APNS" or "WNS" or
            "PostgreSQL" or "ExternalService";
}
