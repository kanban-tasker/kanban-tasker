using KanbanTasker.DataAccess;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace KanbanTasker.DataAccess.Migrations.Sqlite;

public sealed class SqliteDesignTimeDbContextFactory : IDesignTimeDbContextFactory<KanbanDbContext>
{
    public KanbanDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<KanbanDbContext>()
            .UseSqlite(
                Environment.GetEnvironmentVariable("KANBAN_MIGRATION_CONNECTION") ??
                    throw new InvalidOperationException("Set KANBAN_MIGRATION_CONNECTION explicitly."),
                provider => provider.MigrationsAssembly(typeof(SqliteDesignTimeDbContextFactory).Assembly.GetName().Name))
            .Options;

        return new KanbanDbContext(options);
    }
}
