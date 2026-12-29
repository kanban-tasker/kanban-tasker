using KanbanTasker.DataAccess;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace KanbanTasker.DataAccess.Migrations.Postgres;

public sealed class PostgresDesignTimeDbContextFactory : IDesignTimeDbContextFactory<KanbanDbContext>
{
    public KanbanDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<KanbanDbContext>()
            .UseNpgsql(
                Environment.GetEnvironmentVariable("KANBAN_MIGRATION_CONNECTION") ??
                    throw new InvalidOperationException("Set KANBAN_MIGRATION_CONNECTION explicitly."),
                provider => provider.MigrationsAssembly(typeof(PostgresDesignTimeDbContextFactory).Assembly.GetName().Name))
            .Options;

        return new KanbanDbContext(options);
    }
}
