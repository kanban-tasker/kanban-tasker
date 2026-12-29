using KanbanTasker.DataAccess;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Api.Tests;

internal sealed class TestDbFactory : IDbContextFactory<KanbanDbContext>, IDisposable
{
    private readonly SqliteConnection _keeperConnection;
    private readonly DbContextOptions<KanbanDbContext> _options;

    public TestDbFactory()
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = $"kanban-tests-{Guid.NewGuid():N}",
            Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        _keeperConnection = new SqliteConnection(connectionString);
        _keeperConnection.Open();
        _options = new DbContextOptionsBuilder<KanbanDbContext>()
            .UseSqlite(connectionString)
            .Options;

        using var db = CreateDbContext();
        db.Database.EnsureCreated();
    }

    public KanbanDbContext CreateDbContext() => new(_options);

    public void Dispose() => _keeperConnection.Dispose();
}
