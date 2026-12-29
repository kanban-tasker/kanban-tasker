using KanbanTasker.DataAccess;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace KanbanTasker.DataAccess.Migrations.SqlServer;

public sealed class SqlServerDesignTimeDbContextFactory : IDesignTimeDbContextFactory<KanbanDbContext>
{
    public KanbanDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<KanbanDbContext>()
            .UseSqlServer(
                Environment.GetEnvironmentVariable("KANBAN_MIGRATION_CONNECTION") ??
                    throw new InvalidOperationException("Set KANBAN_MIGRATION_CONNECTION explicitly."),
                provider => provider.MigrationsAssembly(typeof(SqlServerDesignTimeDbContextFactory).Assembly.GetName().Name))
            .Options;

        return new KanbanDbContext(options);
    }
}
