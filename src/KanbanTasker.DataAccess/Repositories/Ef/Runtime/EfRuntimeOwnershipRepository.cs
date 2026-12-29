using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfRuntimeOwnershipRepository(IDbContextFactory<KanbanDbContext> factory) : IRuntimeOwnershipRepository
{
    public const string SingleTopologyName = "single";

    public Task<bool> TryAcquireAsync(Guid ownerToken, int leaseSeconds, CancellationToken cancellationToken) =>
        WriteLeaseAsync(ownerToken, leaseSeconds, acquiring: true, cancellationToken);

    public Task<bool> RenewAsync(Guid ownerToken, int leaseSeconds, CancellationToken cancellationToken) =>
        WriteLeaseAsync(ownerToken, leaseSeconds, acquiring: false, cancellationToken);

    public async Task ReleaseAsync(Guid ownerToken, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        await db.Set<Entities.RuntimeOwnershipEntity>()
            .Where(row => row.Name == SingleTopologyName && row.OwnerToken == ownerToken)
            .ExecuteUpdateAsync(update => update
                .SetProperty(row => row.OwnerToken, Guid.Empty)
                .SetProperty(row => row.LeaseExpiresAt, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc)), cancellationToken);
    }

    private async Task<bool> WriteLeaseAsync(Guid ownerToken, int leaseSeconds, bool acquiring, CancellationToken cancellationToken)
    {
        if (ownerToken == Guid.Empty)
        {
            throw new ArgumentException("Runtime ownership requires a fresh owner token.", nameof(ownerToken));
        }

        if (leaseSeconds is < 1 or > 300)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseSeconds));
        }

        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        var syntax = LeaseSql.For(db);
        var predicate = acquiring
            ? $"({syntax.Owner} = {{0}} OR {syntax.Expires} <= {syntax.Now})"
            : $"{syntax.Owner} = {{0}} AND {syntax.Expires} > {syntax.Now}";
        // Only provider-owned SQL fragments are composed. Owner, duration and row identity are parameters.
        var sql = $"UPDATE {syntax.Table} SET {syntax.Owner} = {{0}}, {syntax.Expires} = {syntax.Deadline} " +
                  $"WHERE {syntax.Name} = {{2}} AND {predicate}";
        var changed = await db.Database.ExecuteSqlRawAsync(sql,
            new object[] { ownerToken, leaseSeconds, SingleTopologyName }, cancellationToken);
        return changed == 1;
    }

    private sealed record LeaseSql(string Table, string Name, string Owner, string Expires, string Now, string Deadline)
    {
        public static LeaseSql For(KanbanDbContext db)
        {
            if (db.Database.IsNpgsql())
            {
                return new("\"RuntimeOwnership\"", "\"Name\"", "\"OwnerToken\"", "\"LeaseExpiresAt\"",
                    "CURRENT_TIMESTAMP", "CURRENT_TIMESTAMP + ({1} * INTERVAL '1 second')");
            }

            if (db.Database.IsSqlServer())
            {
                return new("[RuntimeOwnership]", "[Name]", "[OwnerToken]", "[LeaseExpiresAt]",
                    "SYSUTCDATETIME()", "DATEADD(second, {1}, SYSUTCDATETIME())");
            }

            if (db.Database.IsSqlite())
            {
                return new("RuntimeOwnership", "Name", "OwnerToken", "LeaseExpiresAt",
                    "strftime('%Y-%m-%d %H:%M:%f', 'now')", "strftime('%Y-%m-%d %H:%M:%f', 'now', '+' || {1} || ' seconds')");
            }

            throw new NotSupportedException("Runtime ownership requires a supported relational database.");
        }
    }
}
