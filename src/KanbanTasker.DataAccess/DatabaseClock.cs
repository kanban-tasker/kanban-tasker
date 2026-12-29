using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess;

public static class DatabaseClock
{
    // Use only for persisted scheduling timestamps. Ownership comparisons must
    // still evaluate database time inside the conditional mutation statement.
    public static async Task<DateTime> GetUtcNowAsync(KanbanDbContext db, CancellationToken cancellationToken)
    {
        var sql = db.Database.ProviderName switch
        {
            "Npgsql.EntityFrameworkCore.PostgreSQL" => "SELECT clock_timestamp() AS \"Value\"",
            // Match DateTime.UtcNow's SQL Server translation/precision in due predicates.
            "Microsoft.EntityFrameworkCore.SqlServer" => "SELECT GETUTCDATE() AS [Value]",
            "Microsoft.EntityFrameworkCore.Sqlite" => "SELECT strftime('%Y-%m-%d %H:%M:%f', 'now') AS Value",
            _ => throw new NotSupportedException("The configured database does not provide a supported UTC clock.")
        };

        var value = await db.Database.SqlQueryRaw<DateTime>(sql).SingleAsync(cancellationToken);
        return DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }
}
