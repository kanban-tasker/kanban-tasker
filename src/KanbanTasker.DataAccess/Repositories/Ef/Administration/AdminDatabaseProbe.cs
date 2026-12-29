using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class AdminDatabaseProbe(IDbContextFactory<KanbanDbContext> factory) : IAdminSystemProbe
{
    public string Key => "database";
    public string Kind => "connectivity";

    public async Task<AdminProbeResult> CheckAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await db.Database.OpenConnectionAsync(ct);
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT 1";
        _ = await command.ExecuteScalarAsync(ct);
        return new("available");
    }
}
