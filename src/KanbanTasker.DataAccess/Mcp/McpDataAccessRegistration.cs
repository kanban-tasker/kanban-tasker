using KanbanTasker.DataAccess.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace KanbanTasker.DataAccess.Mcp;

public static class McpDataAccessRegistration
{
    /// <summary>Call only after the host has accepted an enabled PostgreSQL configuration.</summary>
    public static IServiceCollection AddMcpDataAccess(this IServiceCollection services)
    {
        services.AddScoped<McpRuntimeControlStore>();
        services.AddDbContext<McpDbContext>((provider, builder) =>
        {
            var database = provider.GetRequiredService<KanbanDataAccessOptions>();
            if (database.Provider != KanbanDatabaseProvider.Postgres)
            {
                throw new InvalidOperationException("Remote MCP requires PostgreSQL.");
            }

            builder.AddInterceptors(provider.GetServices<Microsoft.EntityFrameworkCore.Diagnostics.DbConnectionInterceptor>());
            builder.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>(), options =>
            {
                options.MigrationsAssembly("KanbanTasker.DataAccess.Migrations.Postgres");
                options.MigrationsHistoryTable(McpDbContext.MigrationHistoryTable, McpDbContext.Schema);

                if (database.Budget.CommandTimeoutSeconds is { } timeout)
                {
                    options.CommandTimeout(timeout);
                }
            });

            builder.UseOpenIddict();
        });

        return services;
    }
}
