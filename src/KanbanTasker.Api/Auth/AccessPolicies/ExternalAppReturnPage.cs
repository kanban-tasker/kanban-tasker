using System.Text.Encodings.Web;
using System.Text.Json;

namespace KanbanTasker.Api.Auth;

internal static class ExternalAppReturnPage
{
    public static bool CanHandle(string target, IEnumerable<string> allowedReturnUrls) =>
        Uri.TryCreate(target, UriKind.Absolute, out var uri) &&
        string.IsNullOrEmpty(uri.UserInfo) &&
        allowedReturnUrls.Any(allowed => IsExactReturnTarget(uri, allowed));

    public static string Create(HttpResponse response, string target, IEnumerable<string> allowedReturnUrls)
    {
        if (!CanHandle(target, allowedReturnUrls))
        {
            throw new ArgumentException("The external application return URL is not supported.", nameof(target));
        }

        var nonce = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        response.Headers.CacheControl = "no-store, no-cache, max-age=0";
        response.Headers.Pragma = "no-cache";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers.ContentSecurityPolicy =
            $"default-src 'none'; style-src 'nonce-{nonce}'; script-src 'nonce-{nonce}'; " +
            "base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

        var encodedTarget = HtmlEncoder.Default.Encode(target);
        var jsonTarget = JsonSerializer.Serialize(target);
        return $$"""
            <!doctype html>
            <html lang="en">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <meta name="robots" content="noindex,nofollow">
              <title>Returning to Kanban Tasker</title>
              <style nonce="{{nonce}}">
                :root { color-scheme: light dark; font-family: system-ui, sans-serif; }
                body { min-height: 100vh; margin: 0; display: grid; place-items: center; background: Canvas; color: CanvasText; }
                main { width: min(32rem, calc(100% - 2rem)); text-align: center; }
                a { display: inline-block; margin-top: 1rem; padding: .7rem 1rem; border-radius: .5rem; background: #2563eb; color: white; text-decoration: none; }
              </style>
            </head>
            <body>
              <main>
                <h1>Returning to Kanban Tasker</h1>
                <p>Kanban Tasker should open automatically. This tab will close when the browser permits it.</p>
                <a id="open-app" href="{{encodedTarget}}">Open Kanban Tasker</a>
              </main>
              <script nonce="{{nonce}}">
                const target = {{jsonTarget}};
                const launch = () => {
                  window.location.href = target;
                  window.setTimeout(() => window.close(), 1250);
                };
                document.getElementById('open-app').addEventListener('click', () => {
                  window.setTimeout(() => window.close(), 1250);
                });
                launch();
              </script>
            </body>
            </html>
            """;
    }

    private static bool IsExactReturnTarget(Uri target, string allowed)
    {
        if (!Uri.TryCreate(allowed, UriKind.Absolute, out var expected) ||
            expected.Scheme is not (PackageDefaults.Scheme or PackageDefaults.Staging or PackageDefaults.Acceptance) ||
            !string.IsNullOrEmpty(expected.Query) ||
            !string.IsNullOrEmpty(expected.Fragment) ||
            !string.IsNullOrEmpty(target.Fragment))
        {
            return false;
        }

        return target.Scheme.Equals(expected.Scheme, StringComparison.OrdinalIgnoreCase) &&
               target.Host.Equals(expected.Host, StringComparison.OrdinalIgnoreCase) &&
               target.Port == expected.Port &&
               target.AbsolutePath.Equals(expected.AbsolutePath, StringComparison.Ordinal);
    }
}
