using KanbanTasker.Api.Hosting;
using KanbanTasker.DataAccess.Mcp;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Api.Mcp.Hosting;

public static class McpStartupMigrations
{
    public static async Task ApplyLocalMcpMigrationsAsync(this WebApplication app, McpHostModule module,
        HostingModeState hosting, RuntimeProfile runtime)
    {
        if (!module.IsRegistered || !app.Environment.IsDevelopment() ||
            !HostingDatabaseInitializationPolicy.ShouldApplyMigrations(hosting, runtime.Runtime.Migrations))
        {
            return;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(app.Lifetime.ApplicationStopping);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));

        try
        {
            await using var scope = app.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            await database.Database.MigrateAsync(deadline.Token);
        }
        catch (Exception exception) when (exception is Npgsql.NpgsqlException or TimeoutException or
            OperationCanceledException or InvalidOperationException)
        {
            app.Lifetime.ApplicationStopping.ThrowIfCancellationRequested();

            // Optional schema failure must not take ordinary REST down. The module's
            // pending-migration probe denies access until its schema is complete.
            // Provider exception details may contain credentials or SQL; omit them.
            app.Logger.LogWarning("Local MCP schema initialization failed; MCP remains unavailable.");
        }
    }
}
