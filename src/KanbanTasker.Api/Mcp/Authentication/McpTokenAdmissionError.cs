namespace KanbanTasker.Api.Mcp.Authentication;

/// <summary>Token endpoint error bodies for transient admission or processing failures.</summary>
internal static class McpTokenAdmissionError
{
    public static Task WriteAsync(HttpContext http, CancellationToken cancellationToken)
    {
        // Preserve the caller's status and retry interval. Other routes keep their
        // existing response contracts; no credentials or request values are echoed.
        if (http.Request.Path != McpProtocolSurface.Token || !HttpMethods.IsPost(http.Request.Method))
        {
            return Task.CompletedTask;
        }

        return http.Response.WriteAsJsonAsync(new
        {
            error = "temporarily_unavailable",
            error_description = "Connection service is unavailable. Retry later."
        }, cancellationToken);
    }
}
