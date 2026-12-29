using Microsoft.AspNetCore;
using OpenIddict.Abstractions;
using OpenIddict.Server;

namespace KanbanTasker.Api.Mcp.Authentication;

internal sealed record McpResumedAuthorization(string Handle, string BrowserBinding);

/// <summary>Restores server-owned parameters before normal OAuth validation runs again.</summary>
public sealed class McpAuthorizationResumeHandler(McpAuthorizationTransactions transactions, McpBrowserBinding binding)
    : IOpenIddictServerHandler<OpenIddictServerEvents.ExtractAuthorizationRequestContext>
{
    public const string HandleParameter = "kanban_request";

    public async ValueTask HandleAsync(OpenIddictServerEvents.ExtractAuthorizationRequestContext context)
    {
        var http = context.Transaction.GetHttpRequest()?.HttpContext
            ?? throw new InvalidOperationException("An HTTP authorization request is required.");
        var isPost = HttpMethods.IsPost(http.Request.Method);
        var fields = isPost
            ? (IEnumerable<KeyValuePair<string, Microsoft.Extensions.Primitives.StringValues>>)await http.Request.ReadFormAsync(context.CancellationToken)
            : http.Request.Query;
        var parameters = fields.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        if (!parameters.TryGetValue(HandleParameter, out var handles))
        {
            if (isPost)
            {
                Reject(context);
            }
            return;
        }

        var allowed = isPost
            ? new[] { HandleParameter, "decision", "workspaces", "scopes" }
            : [HandleParameter];
        var browser = binding.Read(http.Request);
        if (handles.Count != 1 || browser is null || parameters.Keys.Any(key => !allowed.Contains(key, StringComparer.Ordinal)))
        {
            Reject(context);
            return;
        }

        var handle = handles[0] ?? string.Empty;
        var stored = await transactions.ReadAsync(handle, browser, context.CancellationToken);
        if (stored is null)
        {
            Reject(context);
            return;
        }

        context.Request = stored.ToProtocolRequest();
        http.Features.Set(new McpResumedAuthorization(handle, browser));
    }

    private static void Reject(OpenIddictServerEvents.ExtractAuthorizationRequestContext context) =>
        context.Reject(OpenIddictConstants.Errors.InvalidRequest, "The authorization request is invalid or expired. Start a new connection.");
}
