using KanbanTasker.DataAccess;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Api.Hosting;

public static class SchemaCompatibilityValidator
{
    public static async Task RequireAppliedMigrationsAsync(KanbanDbContext db, CancellationToken cancellationToken = default)
    {
        var known = db.Database.GetMigrations().ToArray();
        if (known.Length == 0)
        {
            throw new InvalidOperationException("Explicit migration startup requires a provider migration assembly.");
        }

        var applied = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        if (known.Any(migration => !applied.Contains(migration)))
        {
            throw new InvalidOperationException(
                "The database has not applied the schema migrations required by this binary. " +
                "Run the reviewed provider migration deployment before starting the application.");
        }
    }
}
