using System.Text.Json;
using KanbanTasker.Api.Mcp.Hosting;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Mcp.BrowserUi;

internal static class McpBrowserUiRegistration
{
    public static McpBrowserUiModule CreateMcpBrowserUi(this WebApplication app, McpHostModule mcpModule)
    {
        try
        {
            if (!app.Configuration.GetValue<bool>(McpBrowserUiOptions.SectionName + ":Enabled"))
                return new("disabled");
            var options = app.Configuration.GetSection(McpBrowserUiOptions.SectionName).Get<McpBrowserUiOptions>();
            var mcp = app.Services.GetRequiredService<IOptionsMonitor<McpOptions>>().CurrentValue;
            if (!mcpModule.IsRegistered || options?.IsValid(mcp, app.Configuration) != true)
                return new("configuration_invalid");
            var bundle = McpBrowserUiBundle.Load(Path.Combine(app.Environment.ContentRootPath, "mcp-browser-ui"), options.ManifestSha256);
            return new("admitted", mcp.Issuer, bundle, options.CreateConfiguration(mcp.Issuer, bundle.Revision));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or ArgumentException or FormatException or System.Security.Cryptography.CryptographicException or
            DllNotFoundException or EntryPointNotFoundException)
        {
            // Optional browser hosting must not disable ordinary API behavior or expose paths/configuration in logs.
            return new("bundle_invalid");
        }
    }
}
