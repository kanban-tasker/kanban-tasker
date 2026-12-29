using KanbanTasker.DataAccess.Mcp;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace KanbanTasker.DataAccess.Migrations.Postgres;

public sealed class McpDesignTimeDbContextFactory : IDesignTimeDbContextFactory<McpDbContext>
{
    public McpDbContext CreateDbContext(string[] args)
    {
        // Model generation does not connect. Applying a migration requires the explicit
        // migration runner to supply its credential through the environment.
        var connection = Environment.GetEnvironmentVariable("KANBAN_MIGRATION_CONNECTION") ??
                    throw new InvalidOperationException("Set KANBAN_MIGRATION_CONNECTION explicitly.");

        var builder = new DbContextOptionsBuilder<McpDbContext>();
        builder.UseNpgsql(connection, options =>
        {
            options.MigrationsAssembly(typeof(McpDesignTimeDbContextFactory).Assembly.GetName().Name);
            options.MigrationsHistoryTable(McpDbContext.MigrationHistoryTable, McpDbContext.Schema);
        });
        builder.UseOpenIddict();

        return new McpDbContext(builder.Options);
    }
}
