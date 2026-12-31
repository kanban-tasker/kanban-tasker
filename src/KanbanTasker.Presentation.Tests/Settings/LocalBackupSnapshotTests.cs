using System.IO.Compression;
using KanbanTasker.WinUI.Configuration;
using KanbanTasker.WinUI.Services.OneDrive;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class LocalBackupSnapshotTests
{
    [Fact]
    public async Task SnapshotReleasesDatabaseHandlesForImmediatePackagingAndRestore()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var live = root.CreateSubdirectory("live").FullName;
            var snapshot = Path.Combine(root.FullName, "snapshot");
            var package = Path.Combine(root.FullName, "backup.zip");
            var extracted = Path.Combine(root.FullName, "extracted");
            var options = new ClientEnvironmentOptions { DataRoot = live };
            var provider = new WinUiLocalBackupSnapshotProvider(new ConfigurationBuilder().Build(), options);
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(live, "kanban-tasker.db"),
                Pooling = false
            }.ToString();
            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE Items (Title TEXT); INSERT INTO Items VALUES ('Original');";
                await command.ExecuteNonQueryAsync();
            }

            await provider.CreateSnapshotAsync(live, snapshot);
            await ZipFile.CreateFromDirectoryAsync(snapshot, package, CompressionLevel.Fastest, includeBaseDirectory: false);
            await ZipFile.ExtractToDirectoryAsync(package, extracted);
            await provider.ValidateSnapshotAsync(extracted);
            Directory.Move(live, Path.Combine(root.FullName, "previous"));
            Directory.Move(extracted, live);

            await using var restored = new SqliteConnection(connectionString);
            await restored.OpenAsync();
            await using var read = restored.CreateCommand();
            read.CommandText = "SELECT Title FROM Items";
            Assert.Equal("Original", await read.ExecuteScalarAsync());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
