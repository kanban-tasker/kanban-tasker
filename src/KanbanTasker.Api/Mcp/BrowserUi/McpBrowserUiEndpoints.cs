using System.Globalization;
using System.Text.RegularExpressions;
using KanbanTasker.Api.Mcp.Transport;
using Microsoft.Net.Http.Headers;

namespace KanbanTasker.Api.Mcp.BrowserUi;

internal sealed class McpBrowserUiModule(string reason, string issuer = "", McpBrowserUiBundle? bundle = null, byte[]? configuration = null)
{
    public bool IsAdmitted => bundle is not null;
    public string ReasonCode { get; } = reason;

    public IResult? RootResult(HttpContext context)
    {
        if (!IsAdmitted) return null;
        SetRootVariation(context.Response);
        return IsBrowserDocument(context.Request) && McpRequestAuthority.Matches(context.Request, issuer)
            ? Document(bundle!.Read("/index.html")) : null;
    }

    public void Map(IEndpointRouteBuilder endpoints)
    {
        if (bundle is null) return;
        MapFile(endpoints, "/mcp/connect", bundle.Read("/index.html"), "text/html; charset=utf-8", false);
        MapFile(endpoints, "/boards", bundle.Read("/index.html"), "text/html; charset=utf-8", false);
        MapFile(endpoints, "/account", bundle.Read("/index.html"), "text/html; charset=utf-8", false);
        MapFile(endpoints, "/workspaces", bundle.Read("/index.html"), "text/html; charset=utf-8", false);
        MapFile(endpoints, "/env-config.js", configuration!, "text/javascript; charset=utf-8", false);
        foreach (var path in bundle.PublicPaths)
        {
            MapFile(endpoints, path, bundle.Read(path), ContentType(path),
                path.StartsWith("/assets/", StringComparison.Ordinal));
        }
    }

    private void MapFile(IEndpointRouteBuilder endpoints, string path, ReadOnlyMemory<byte> bytes, string contentType, bool immutable)
    {
        endpoints.MapMethods(path, [HttpMethods.Get, HttpMethods.Head], (HttpContext context) =>
            string.Equals(context.Request.Path.Value, path, StringComparison.Ordinal) &&
            McpRequestAuthority.Matches(context.Request, issuer)
                ? (IResult)new BrowserFileResult(bytes, contentType, immutable) : Results.NotFound()).AllowAnonymous();
    }

    private static IResult Document(ReadOnlyMemory<byte> bytes) => new BrowserFileResult(bytes, "text/html; charset=utf-8", false);

    private static string ContentType(string path) => Path.GetExtension(path) switch
    {
        ".html" => "text/html; charset=utf-8", ".js" => "text/javascript; charset=utf-8", ".css" => "text/css; charset=utf-8",
        ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".svg" => "image/svg+xml",
        ".webp" => "image/webp", ".avif" => "image/avif", ".ico" => "image/x-icon", ".woff" => "font/woff",
        ".woff2" => "font/woff2", ".ttf" => "font/ttf", ".otf" => "font/otf",
        _ => throw new InvalidOperationException("mcp_browser_ui_content_type_invalid")
    };

    internal static bool IsBrowserDocument(HttpRequest request)
    {
        if (!(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) ||
            request.Headers["Sec-Fetch-Mode"] != "navigate" || request.Headers["Sec-Fetch-Dest"] != "document") return false;
        if (!MediaTypeHeaderValue.TryParseStrictList(request.Headers.Accept.Select(value => value ?? "").ToArray(), out var accepted)) return false;
        var qualities = new List<(string MediaType, double Quality)>();
        foreach (var value in accepted)
        {
            if (!TryQuality(value, out var quality)) return false;
            qualities.Add((value.MediaType.ToString(), quality));
        }
        var html = qualities.Where(value => value.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase))
            .Select(value => value.Quality).DefaultIfEmpty(0).Min();
        var json = qualities.Where(value => value.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase))
            .Select(value => value.Quality).DefaultIfEmpty(0).Max();
        return html > 0 && json < html;
    }

    private static bool TryQuality(MediaTypeHeaderValue value, out double quality)
    {
        quality = 1;
        var parameters = value.Parameters.Where(parameter => parameter.Name.Equals("q", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (parameters.Length == 0) return true;
        if (parameters.Length != 1) return false;
        var raw = parameters[0].Value.ToString();
        return raw.Length <= 5 && Regex.IsMatch(raw, @"\A(?:0(?:\.[0-9]{0,3})?|1(?:\.0{0,3})?)\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking) &&
            double.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out quality);
    }

    private static void SetRootVariation(HttpResponse response)
    {
        response.Headers.CacheControl = "no-store";
        response.Headers.Append(HeaderNames.Vary, "Accept, Sec-Fetch-Mode, Sec-Fetch-Dest");
    }

    private sealed class BrowserFileResult(ReadOnlyMemory<byte> bytes, string contentType, bool immutable) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var response = httpContext.Response;
            response.ContentType = contentType;
            response.ContentLength = bytes.Length;
            response.Headers.CacheControl = immutable ? "public, max-age=31536000, immutable" : "no-store";
            response.Headers["Referrer-Policy"] = "no-referrer";
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["X-Frame-Options"] = "DENY";
            response.Headers["Cross-Origin-Opener-Policy"] = "same-origin-allow-popups";
            response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
            response.Headers["Permissions-Policy"] = "camera=(), geolocation=(), microphone=(), payment=(), usb=()";
            response.Headers["X-Robots-Tag"] = "noindex, nofollow";
            response.Headers.ContentSecurityPolicy = "default-src 'self'; base-uri 'self'; object-src 'none'; frame-ancestors 'none'; form-action 'self'; script-src 'self' https://accounts.google.com/gsi/client; style-src 'self' 'unsafe-inline' https://accounts.google.com/gsi/style; img-src 'self' data: blob: https://lh3.googleusercontent.com; font-src 'self' data:; connect-src 'self' https://login.microsoftonline.com https://accounts.google.com/gsi/; frame-src 'self' https://login.microsoftonline.com https://accounts.google.com/gsi/; worker-src 'self' blob:; manifest-src 'self'";
            if (!HttpMethods.IsHead(httpContext.Request.Method))
                await response.Body.WriteAsync(bytes, httpContext.RequestAborted);
        }
    }
}
