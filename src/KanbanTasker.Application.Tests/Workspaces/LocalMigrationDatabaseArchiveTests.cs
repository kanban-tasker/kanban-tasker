using KanbanTasker.DataAccess.Database;
using Microsoft.Data.Sqlite;
using Xunit;

namespace KanbanTasker.Application.Tests.Workspaces;

public sealed class LocalMigrationDatabaseArchiveTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "kanban-migration-archive-" + Guid.NewGuid().ToString("N"));

    public LocalMigrationDatabaseArchiveTests() => Directory.CreateDirectory(_root);

    [Fact]
    public async Task OnlineBackupIncludesCommittedWalData_AndPreservesSourceIdentity()
    {
        var sourcePath = Path.Combine(_root, "source.db");
        await using var source = new SqliteConnection($"Data Source={sourcePath};Pooling=False");
        await source.OpenAsync();
        await using (var command = source.CreateCommand())
        {
            command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; CREATE TABLE Evidence (Value TEXT NOT NULL); INSERT INTO Evidence VALUES ('committed in WAL');";
            await command.ExecuteNonQueryAsync();
        }
        var backup = await LocalMigrationDatabaseArchive.CreateAsync(sourcePath, Path.Combine(_root, "snapshot.db"));
        await using var read = new SqliteConnection($"Data Source={backup.DatabasePath};Mode=ReadOnly;Pooling=False");
        await read.OpenAsync();
        await using var verify = read.CreateCommand();
        verify.CommandText = "SELECT Value FROM Evidence";
        Assert.Equal("committed in WAL", await verify.ExecuteScalarAsync());
        Assert.Equal(backup.DatabaseIdentity, await LocalMigrationDatabaseArchive.ReadIdentityAsync(sourcePath));
        Assert.Equal(backup.DatabaseIdentity, await LocalMigrationDatabaseArchive.ReadIdentityAsync(backup.DatabasePath));
        var retry = await LocalMigrationDatabaseArchive.CreateAsync(sourcePath, Path.Combine(_root, "snapshot-2.db"));
        Assert.Equal(backup.DatabaseIdentity, retry.DatabaseIdentity);
    }

    [Fact]
    public async Task PreparationReturnsToCallerWhileSqliteIsBusy()
    {
        var sourcePath = Path.Combine(_root, "busy-source.db");
        await using var source = new SqliteConnection($"Data Source={sourcePath};Pooling=False");
        await source.OpenAsync();
        using var transaction = source.BeginTransaction();
        var returned = new TaskCompletionSource<Task<LocalMigrationDatabaseSnapshot>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var caller = new Thread(() =>
        {
            try { returned.SetResult(LocalMigrationDatabaseArchive.CreateAsync(sourcePath, Path.Combine(_root, "busy-snapshot.db"))); }
            catch (Exception error) { returned.SetException(error); }
        }) { IsBackground = true };
        caller.Start();
        Task<LocalMigrationDatabaseSnapshot>? preparation = null;
        try
        {
            // A dispatcher must regain control even while SQLite's synchronous writer is waiting.
            preparation = await returned.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            transaction.Commit();
            caller.Join(TimeSpan.FromSeconds(10));
            preparation ??= await returned.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await preparation;
        }
        Assert.True(File.Exists((await preparation).DatabasePath));
    }

    [Fact]
    public async Task MissingSourceAndExistingArchiveFailWithoutOverwriting()
    {
        var sourcePath = Path.Combine(_root, "source.db");
        var destination = Path.Combine(_root, "preserved.db");
        await File.WriteAllTextAsync(destination, "preserve this");
        await Assert.ThrowsAsync<FileNotFoundException>(() => LocalMigrationDatabaseArchive.CreateAsync(sourcePath, destination));
        Assert.False(File.Exists(sourcePath));
        await using (var source = new SqliteConnection($"Data Source={sourcePath};Pooling=False"))
        {
            await source.OpenAsync();
        }
        await Assert.ThrowsAsync<IOException>(() => LocalMigrationDatabaseArchive.CreateAsync(sourcePath, destination));
        Assert.Equal("preserve this", await File.ReadAllTextAsync(destination));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
