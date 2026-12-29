using System.Text.Json;
using KanbanTasker.Api.Mcp.Authentication;
using Microsoft.Extensions.Options;
using KanbanTasker.Api.Mcp.Admission;

namespace KanbanTasker.Api.Mcp.Transport;

/// <summary>Bounds MCP input before credential/database work; the SDK still owns JSON-RPC.</summary>
public sealed class McpTransportRequestMiddleware(RequestDelegate next)
{
    public const int MaximumRequestBytes = 64 * 1024;

    public async Task InvokeAsync(
        HttpContext http,
        IOptionsMonitor<McpOptions> options)
    {
        if (http.GetEndpoint()?.Metadata.GetMetadata<McpEndpointMetadata>() is null)
        {
            await next(http);
            return;
        }

        http.Response.Headers.CacheControl = "no-store";
        var settings = options.CurrentValue;
        if (!settings.Enabled || !settings.OAuthEnabled)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!McpRequestAuthority.Matches(http.Request, settings.Issuer))
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (!HasAllowedOrigin(http, settings))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var admission = http.RequestServices.GetRequiredService<McpTransportAdmission>();
        if (!await admission.StartAsync(http)) return;

        if (!HttpMethods.IsPost(http.Request.Method))
        {
            await next(http);
            return;
        }

        await InvokeWithBoundedBodyAsync(http, admission);
    }

    private async Task InvokeWithBoundedBodyAsync(HttpContext http, McpTransportAdmission admission)
    {
        if (http.Request.ContentLength > MaximumRequestBytes)
        {
            if (await admission.ChargeAsync(http)) http.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        var originalBody = http.Request.Body;
        var originalCancellation = http.RequestAborted;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(originalCancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        await using var body = new MemoryStream();
        http.RequestAborted = deadline.Token;

        try
        {
            if (!await McpBodyBuffer.CopyAsync(originalBody, body, MaximumRequestBytes, deadline.Token))
            {
                if (await admission.ChargeAsync(http)) http.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            }

            body.Position = 0;
            try
            {
                using var document = await JsonDocument.ParseAsync(body,
                    new JsonDocumentOptions { MaxDepth = 16 }, deadline.Token);
            }
            catch (JsonException)
            {
                if (await admission.ChargeAsync(http)) http.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            body.Position = 0;
            http.Request.Body = body;
            await next(http);
        }
        catch (OperationCanceledException) when (!originalCancellation.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            // A timeout is not evidence that a mutation rolled back.
            if (!http.Response.HasStarted)
            {
                http.Response.StatusCode = StatusCodes.Status504GatewayTimeout;
            }
            else
            {
                http.Abort();
            }
        }
        finally
        {
            http.Request.Body = originalBody;
            http.RequestAborted = originalCancellation;
        }
    }

    private static bool HasAllowedOrigin(HttpContext http, McpOptions settings)
    {
        var origins = http.Request.Headers.Origin;
        if (origins.Count == 0)
        {
            return true;
        }

        return origins.Count == 1 && !string.IsNullOrWhiteSpace(origins[0]) &&
               settings.AllowedOrigins.Contains(origins[0], StringComparer.Ordinal);
    }
}
