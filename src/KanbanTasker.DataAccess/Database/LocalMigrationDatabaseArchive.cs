using Microsoft.Data.Sqlite;

namespace KanbanTasker.DataAccess.Database;

public sealed record LocalMigrationDatabaseSnapshot(Guid DatabaseIdentity, string DatabasePath);

/// <summary>Local SQLite-only identity and online backup. Never copies a live database file without its WAL.</summary>
public static class LocalMigrationDatabaseArchive
{
    private const string IdentityTable = "__KanbanLocalMigrationSource";

    public static async Task<Guid?> ReadIdentityAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        await using var source = OpenExisting(sourcePath);
        await source.OpenAsync(cancellationToken);
        await using var exists = source.CreateCommand();
        exists.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$name";
        exists.Parameters.AddWithValue("$name", IdentityTable);
        if (Convert.ToInt64(await exists.ExecuteScalarAsync(cancellationToken)) == 0) return null;
        await using var read = source.CreateCommand();
        read.CommandText = $"SELECT Identity FROM {IdentityTable} WHERE Id=1";
        var value = await read.ExecuteScalarAsync(cancellationToken) as string;
        if (!Guid.TryParseExact(value, "D", out var identity) || identity == Guid.Empty)
            throw new InvalidDataException("The local database migration identity is invalid. Recovery requires review.");
        return identity;
    }

    // SQLite backup and durable flush are synchronous I/O, including with async ADO methods.
    // Own both connections on a worker so preserving a large WAL cannot block WinUI progress.
    public static Task<LocalMigrationDatabaseSnapshot> CreateAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default) =>
        Task.Run(() => CreateCoreAsync(sourcePath, destinationPath, cancellationToken), cancellationToken);

    private static async Task<LocalMigrationDatabaseSnapshot> CreateCoreAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
    {
        var destination = Path.GetFullPath(destinationPath);
        if (Path.GetFullPath(sourcePath).Equals(destination, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The migration archive must not replace the source database.");
        await using var source = OpenExisting(sourcePath);
        await source.OpenAsync(cancellationToken);
        await using (var transaction = await source.BeginTransactionAsync(cancellationToken))
        {
            await using var command = source.CreateCommand();
            command.Transaction = (SqliteTransaction)transaction;
            command.CommandText = $"CREATE TABLE IF NOT EXISTS {IdentityTable} (Id INTEGER PRIMARY KEY CHECK(Id=1), Identity TEXT NOT NULL); INSERT OR IGNORE INTO {IdentityTable} (Id, Identity) VALUES (1, $identity);";
            command.Parameters.AddWithValue("$identity", Guid.NewGuid().ToString("D"));
            await command.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        var identity = await ReadIdentityAsync(sourcePath, cancellationToken)
            ?? throw new InvalidDataException("The local database identity could not be preserved.");
        cancellationToken.ThrowIfCancellationRequested();
        // Reserve the exact destination exclusively. A failed archive remains preserved but is never marked prepared.
        using (new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        await using var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destination, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        await target.OpenAsync(cancellationToken);
        source.BackupDatabase(target);
        await target.CloseAsync();
        using (var flush = new FileStream(destination, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            flush.Flush(flushToDisk: true);
        return new LocalMigrationDatabaseSnapshot(identity, destination);
    }

    private static SqliteConnection OpenExisting(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("The local database is missing; no migration was started.");
        return new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = fullPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
    }
}
