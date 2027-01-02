using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;

namespace KanbanTasker.WinUI.Services.OneDrive;

public sealed class WinUiLocalBackupSnapshotProvider : ILocalBackupSnapshotProvider
{
    private const int CurrentBackupVersion = 1;
    private const string MetadataFileName = "backup-metadata.json";
    private const string DefaultDatabaseFileName = "kanban-tasker.db";

    private readonly string _databasePath;

    public WinUiLocalBackupSnapshotProvider(
        IConfiguration configuration,
        Configuration.ClientEnvironmentOptions clientEnvironment)
    {
        var configured = configuration.GetConnectionString("SQLite")
            ?? $"Data Source={Path.Combine(clientEnvironment.ExpandedDataRoot, DefaultDatabaseFileName)}";
        var expanded = Environment.ExpandEnvironmentVariables(configured);
        _databasePath = Path.GetFullPath(new SqliteConnectionStringBuilder(expanded).DataSource);
    }

    public async Task CreateSnapshotAsync(
        string liveAppDataRoot,
        string stagingRoot,
        CancellationToken cancellationToken = default)
    {
        await Task.Run(() => CopyNonDatabaseFiles(liveAppDataRoot, stagingRoot, cancellationToken), cancellationToken);

        var databaseFileName = Path.GetFileName(_databasePath);
        var stagedDatabasePath = Path.Combine(stagingRoot, databaseFileName);
        Directory.CreateDirectory(Path.GetDirectoryName(stagedDatabasePath)!);

        cancellationToken.ThrowIfCancellationRequested();
        // A pooled handle can keep the snapshot locked when the ZIP writer opens it.
        await using (var source = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Pooling = false,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Shared
        }.ToString()))
        await using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = stagedDatabasePath,
            Pooling = false,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString()))
        {
            await source.OpenAsync(cancellationToken);
            await destination.OpenAsync(cancellationToken);
            source.BackupDatabase(destination);
        }

        var metadata = new BackupMetadata(
            DateTimeOffset.UtcNow,
            "Kanban Tasker",
            CurrentBackupVersion,
            databaseFileName);
        await File.WriteAllTextAsync(
            Path.Combine(stagingRoot, MetadataFileName),
            JsonSerializer.Serialize(metadata),
            cancellationToken);
    }

    public async Task ValidateSnapshotAsync(string extractedRoot, CancellationToken cancellationToken = default)
    {
        var metadataPath = Path.Combine(extractedRoot, MetadataFileName);
        if (!File.Exists(metadataPath))
        {
            throw new InvalidDataException("Backup metadata is missing.");
        }

        BackupMetadata? metadata;
        await using (var metadataStream = File.OpenRead(metadataPath))
        {
            metadata = await JsonSerializer.DeserializeAsync<BackupMetadata>(
                metadataStream,
                cancellationToken: cancellationToken);
        }

        if (metadata is null || metadata.Version != CurrentBackupVersion ||
            !string.Equals(metadata.App, "Kanban Tasker", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The backup metadata version is not supported.");
        }

        var databaseFileName = string.IsNullOrWhiteSpace(metadata.DatabaseFile)
            ? DefaultDatabaseFileName
            : Path.GetFileName(metadata.DatabaseFile);
        var databasePath = Path.Combine(extractedRoot, databaseFileName);
        if (!File.Exists(databasePath))
        {
            throw new InvalidDataException("The backup does not contain the expected SQLite database.");
        }

        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Pooling = false,
            Mode = SqliteOpenMode.ReadOnly
        }.ToString());
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";
        var result = Convert.ToString(await command.ExecuteScalarAsync(cancellationToken));
        if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The backup SQLite database failed its integrity check.");
        }
    }

    private void CopyNonDatabaseFiles(
        string sourceRoot,
        string destinationRoot,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(destinationRoot);
        if (!Directory.Exists(sourceRoot))
        {
            return;
        }

        foreach (var sourcePath in Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsDatabaseFileOrSidecar(sourcePath) ||
                string.Equals(Path.GetFileName(sourcePath), MetadataFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relativePath = Path.GetRelativePath(sourceRoot, sourcePath);
            var destinationPath = Path.Combine(destinationRoot, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
        }
    }

    private bool IsDatabaseFileOrSidecar(string path)
    {
        var normalized = Path.GetFullPath(path);
        return string.Equals(normalized, _databasePath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalized, _databasePath + "-wal", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalized, _databasePath + "-shm", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalized, _databasePath + "-journal", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record BackupMetadata(
        DateTimeOffset CreatedAt,
        string App,
        int Version,
        string? DatabaseFile = null);
}
