using Microsoft.Identity.Client;
using System;

namespace KanbanTasker.WinUI.Services.OneDrive;

internal static class MicrosoftSystemBrowserOptions
{
    internal static SystemWebViewOptions Create(string protocolScheme)
    {
        var returnUrl = protocolScheme?.ToLowerInvariant() switch
        {
            "kanban-community" => "kanban-community://app/activate",
            "kanban-community-staging" => "kanban-community-staging://app/activate",
            "kanban-community-local-acceptance" => "kanban-community-local-acceptance://app/activate",
            _ => throw new ArgumentException("Unsupported app return protocol.", nameof(protocolScheme))
        };

        return new SystemWebViewOptions
        {
            HtmlMessageSuccess = BuildMessage(
                "Authentication complete",
                "You can close this tab and return to Kanban Tasker.", returnUrl),
            HtmlMessageError = BuildMessage(
                "Authentication was not completed",
                "Return to Kanban Tasker and try signing in again.", returnUrl)
        };
    }

    // MSAL formats these pages with string.Format. Inline styles avoid CSS braces,
    // and the navigation-only return URL contains no authorization result or tokens.
    private static string BuildMessage(string heading, string detail, string returnUrl) => $$"""
        <!doctype html>
        <html lang="en" style="color-scheme:light dark">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1">
          <meta name="color-scheme" content="light dark">
          <title>{{heading}} - Kanban Tasker</title>
        </head>
        <body style="align-items:center;background:Canvas;color:CanvasText;display:flex;font-family:system-ui,sans-serif;justify-content:center;margin:0;min-height:100vh">
          <main style="border:1px solid GrayText;border-radius:16px;box-sizing:border-box;margin:24px;max-width:32rem;padding:32px;text-align:center;width:100%">
            <p style="font-size:14px;font-weight:600;margin:0 0 24px">Kanban Tasker</p>
            <h1 style="font-size:24px;line-height:1.3;margin:0 0 12px">{{heading}}</h1>
            <p style="line-height:1.6;margin:0 0 24px">{{detail}}</p>
            <a href="{{returnUrl}}" style="background:#48c2f9;border-radius:8px;color:#10212b;display:inline-block;font-weight:600;line-height:1.5;padding:12px 20px;text-decoration:none">Open Kanban Tasker</a>
            <p style="font-size:14px;line-height:1.5;margin:20px 0 0">If your browser asks, allow it to open the app.<br>You can also switch back using the taskbar.</p>
          </main>
        </body>
        </html>
        """;
}
