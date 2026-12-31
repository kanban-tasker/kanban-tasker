using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.LegacyMigration;
using KanbanTasker.Shared.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace KanbanTasker.Application.Tests.Workspaces;

public sealed class LegacyKanbanMigrationServiceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ImportAsync_WhenCurrentDatabaseBackupFails_LeavesBothDatabasesUnchanged(bool existingFile)
    {
        await using var fixture = await LegacyMigrationFixture.CreateAsync();
        var legacyPath = await fixture.CreateLegacyDatabaseAsync();
        var legacyBytes = await ReadDatabaseBytesAsync(legacyPath);
        var backupRoot = Path.Combine(fixture.DataPaths.DataRoot, "MigrationBackups");
        var blockedPath = string.Empty;
        fixture.Factory.BeforeCreateContext = () =>
        {
            // The source copy already exists when the destination context is requested.
            // Block that exact attempt's backup, without timing or ACL assumptions.
            var sourceBackup = Directory.GetFiles(backupRoot, "legacy-*.db").Single();
            var timestampFileName = Path.GetFileName(sourceBackup)["legacy-".Length..];
            blockedPath = Path.Combine(backupRoot, $"kanban-tasker-before-legacy-import-{timestampFileName}");
            if (existingFile) File.WriteAllText(blockedPath, "Previous backup");
            else Directory.CreateDirectory(blockedPath);
        };
        var subject = new LegacyKanbanMigrationService(fixture.Factory, fixture.DataPaths);

        var result = await subject.ImportAsync(legacyPath);
        fixture.Factory.BeforeCreateContext = null;

        Assert.False(result.Success);
        Assert.True(result.FoundLegacyDatabase);
        Assert.Empty(result.NewDatabaseBackupPath);
        Assert.Equal(0, result.BoardsImported);
        Assert.Equal(0, result.ColumnsImported);
        Assert.Equal(0, result.TasksImported);
        Assert.Contains("not started", result.ToSummary(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("try again", result.ToSummary(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(result.Warnings, warning => warning.StartsWith("Current database backup failed:"));
        Assert.Equal(legacyBytes, await ReadDatabaseBytesAsync(legacyPath));
        Assert.Equal(legacyBytes, await ReadDatabaseBytesAsync(result.LegacyBackupPath));
        if (existingFile) Assert.Equal("Previous backup", await File.ReadAllTextAsync(blockedPath));
        Assert.Empty(Directory.GetFiles(backupRoot, "*.tmp*"));
        await using var db = await fixture.Factory.CreateDbContextAsync();
        Assert.Single(await db.Workspaces.ToListAsync());
        Assert.Equal("Personal Tasks", (await db.Boards.SingleAsync()).Name);
        Assert.Equal(2, await db.Columns.CountAsync());
        Assert.Equal(new[] { "Add your first task", "Drag cards between columns" },
            await db.Tasks.OrderBy(task => task.Title).Select(task => task.Title).ToArrayAsync());
        Assert.Empty(await db.Tags.ToListAsync());
    }

    [Fact]
    public async Task ImportAsync_WhenCurrentDatabaseFileIsMissing_DoesNotCreateOrImportIt()
    {
        await using var fixture = await LegacyMigrationFixture.CreateAsync();
        var legacyPath = await fixture.CreateLegacyDatabaseAsync();
        var missingPath = Path.Combine(fixture.DataPaths.DataRoot, "missing.db");
        var factory = new TestDbContextFactory(new DbContextOptionsBuilder<KanbanDbContext>()
            .UseSqlite($"Data Source={missingPath}").Options);
        var subject = new LegacyKanbanMigrationService(factory, fixture.DataPaths);

        var result = await subject.ImportAsync(legacyPath);

        Assert.False(result.Success);
        Assert.False(File.Exists(missingPath));
        Assert.Empty(result.NewDatabaseBackupPath);
        Assert.Equal(0, result.BoardsImported);
        Assert.Contains("not started", result.ToSummary(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(result.Warnings, warning => warning.Contains("database file was not found"));
    }

    [Fact]
    public async Task ImportAsync_AssignsImportedDataToLocalWorkspaceAndRemovesSeedBoard()
    {
        await using var fixture = await LegacyMigrationFixture.CreateAsync();
        var legacyPath = await fixture.CreateLegacyDatabaseAsync();
        var subject = new LegacyKanbanMigrationService(fixture.Factory, fixture.DataPaths);

        var result = await subject.ImportAsync(legacyPath);

        Assert.True(result.Success, result.Message);
        Assert.Equal(Path.Combine(fixture.DataPaths.DataRoot, "MigrationBackups"),
            Path.GetDirectoryName(result.LegacyBackupPath));
        Assert.Equal(Path.Combine(fixture.DataPaths.DataRoot, "MigrationBackups"),
            Path.GetDirectoryName(result.NewDatabaseBackupPath));
        Assert.True(File.Exists(result.LegacyBackupPath));
        Assert.True(File.Exists(result.NewDatabaseBackupPath));
        await using var db = await fixture.Factory.CreateDbContextAsync();
        var workspace = await db.Workspaces.SingleAsync();
        var board = await db.Boards.Include(item => item.Tasks).SingleAsync();
        var tag = await db.Tags.SingleAsync();

        Assert.Equal("GPT", board.Name);
        Assert.Equal(workspace.Id, board.WorkspaceId);
        Assert.DoesNotContain(await db.Boards.Select(item => item.Name).ToListAsync(), item => item == "Personal Tasks");
        Assert.Single(board.Tasks);
        Assert.Equal("Legacy card", board.Tasks.Single().Title);
        Assert.Equal(workspace.Id, tag.WorkspaceId);
        Assert.Equal("migration", tag.Name);
        Assert.Equal("MIGRATION", tag.NormalizedName);

        var activeWorkspaceIds = await db.Workspaces
            .Where(item => item.ArchivedAt == null)
            .Select(item => item.Id)
            .ToListAsync();
        var exportBoardCount = await db.Boards.CountAsync(item =>
            item.WorkspaceId != null &&
            activeWorkspaceIds.Contains(item.WorkspaceId.Value) &&
            item.ArchivedAt == null);
        var exportTaskCount = await db.Tasks.CountAsync(item =>
            item.BoardId == board.Id &&
            !item.IsArchived &&
            item.ArchivedAt == null);

        Assert.Equal(1, exportBoardCount);
        Assert.Equal(1, exportTaskCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ImportAsync_CapturesCommittedWalChangesInBothBackups(bool legacyUsesWal)
    {
        await using var fixture = await LegacyMigrationFixture.CreateAsync();
        var legacyPath = await fixture.CreateLegacyDatabaseAsync();
        await using var legacy = new SqliteConnection($"Data Source={legacyPath};Pooling=False");
        if (legacyUsesWal)
        {
            await legacy.OpenAsync();
            await using var command = legacy.CreateCommand();
            command.CommandText = """
                PRAGMA journal_mode=WAL;
                PRAGMA wal_autocheckpoint=0;
                INSERT INTO tblTasks (Id, BoardID, Title, Category, ColumnIndex)
                VALUES (31, 10, 'New legacy card', 'Backlog', 1);
                """;
            await command.ExecuteNonQueryAsync();
            Assert.True(new FileInfo(legacyPath + "-wal").Length > 0);
        }

        await using var current = await fixture.Factory.CreateDbContextAsync();
        await current.Database.OpenConnectionAsync();
        await current.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0;");
        (await current.Workspaces.SingleAsync()).Name = "Changed before import";
        await current.SaveChangesAsync();
        Assert.True(new FileInfo(current.Database.GetDbConnection().DataSource + "-wal").Length > 0);

        var subject = new LegacyKanbanMigrationService(fixture.Factory, fixture.DataPaths);
        var result = await subject.ImportAsync(legacyPath);

        Assert.True(result.Success, result.Message);
        string[] expected = legacyUsesWal ? ["Legacy card", "New legacy card"] : ["Legacy card"];
        Assert.Equal(expected.Length, result.TasksImported);
        Assert.Equal(expected,
            await current.Tasks.AsNoTracking().OrderBy(t => t.Title).Select(t => t.Title).ToArrayAsync());
        Assert.Equal(expected, await ReadLegacyTitlesAsync(result.LegacyBackupPath));
        await using (var backup = new KanbanDbContext(new DbContextOptionsBuilder<KanbanDbContext>()
            .UseSqlite($"Data Source={result.NewDatabaseBackupPath};Mode=ReadOnly;Pooling=False").Options))
        {
            Assert.Equal("Changed before import", (await backup.Workspaces.SingleAsync()).Name);
            Assert.Equal("Personal Tasks", (await backup.Boards.SingleAsync()).Name);
            Assert.Equal(2, await backup.Tasks.CountAsync());
        }

        var backupRoot = Path.Combine(fixture.DataPaths.DataRoot, "MigrationBackups");
        Assert.Equal(new[] { result.LegacyBackupPath, result.NewDatabaseBackupPath }.Order(),
            Directory.GetFiles(backupRoot).Order());
        File.Move(result.LegacyBackupPath, result.LegacyBackupPath + ".moved");
        File.Move(result.NewDatabaseBackupPath, result.NewDatabaseBackupPath + ".moved");
    }

    [Fact]
    public async Task ImportAsync_ClosedWalSourceRemainsAStandaloneFileOnWindows()
    {
        if (!OperatingSystem.IsWindows()) return;

        await using var fixture = await LegacyMigrationFixture.CreateAsync();
        var path = await fixture.CreateLegacyDatabaseAsync();
        await using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=WAL";
            Assert.Equal("wal", await command.ExecuteScalarAsync());
            command.CommandText = "UPDATE tblTasks SET Title = 'Saved before closing'";
            await command.ExecuteNonQueryAsync();
        }
        Assert.False(File.Exists(path + "-wal"));
        Assert.False(File.Exists(path + "-shm"));
        var bytes = await File.ReadAllBytesAsync(path);

        var service = new LegacyKanbanMigrationService(fixture.Factory, fixture.DataPaths);
        var imported = await service.ImportAsync(path);

        Assert.True(imported.Success, imported.Message);
        Assert.Equal(1, imported.TasksImported);
        Assert.Equal(new[] { "Saved before closing" }, await ReadLegacyTitlesAsync(imported.LegacyBackupPath));
        Assert.False(File.Exists(imported.LegacyBackupPath + "-wal"));
        Assert.False(File.Exists(imported.LegacyBackupPath + "-shm"));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
        Assert.False(File.Exists(path + "-wal"));
        Assert.False(File.Exists(path + "-shm"));
    }

    [Fact]
    public async Task ImportAsync_InvalidSourceDoesNotPublishBackupOrChangeCurrentDatabase()
    {
        await using var fixture = await LegacyMigrationFixture.CreateAsync();
        var path = Path.Combine(fixture.DataPaths.DataRoot, "invalid.db");
        await File.WriteAllTextAsync(path, "Not a SQLite database");
        var subject = new LegacyKanbanMigrationService(fixture.Factory, fixture.DataPaths);

        var result = await subject.ImportAsync(path);

        Assert.False(result.Success);
        Assert.Empty(result.LegacyBackupPath);
        Assert.Empty(result.NewDatabaseBackupPath);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(fixture.DataPaths.DataRoot, "MigrationBackups")));
        Assert.Equal("Not a SQLite database", await File.ReadAllTextAsync(path));
        await using var db = await fixture.Factory.CreateDbContextAsync();
        Assert.Equal("Personal Tasks", (await db.Boards.SingleAsync()).Name);
        Assert.Equal(2, await db.Tasks.CountAsync());
    }

    private static async Task<string[]> ReadLegacyTitlesAsync(string path)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Title FROM tblTasks ORDER BY Title";
        await using var reader = await command.ExecuteReaderAsync();
        var titles = new List<string>();
        while (await reader.ReadAsync()) titles.Add(reader.GetString(0));
        return titles.ToArray();
    }

    private static async Task<byte[]> ReadDatabaseBytesAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var bytes = new MemoryStream();
        await stream.CopyToAsync(bytes);
        return bytes.ToArray();
    }

    private sealed class LegacyMigrationFixture : IAsyncDisposable
    {
        private readonly string _tempRoot;

        private LegacyMigrationFixture(string tempRoot, TestDbContextFactory factory)
        {
            _tempRoot = tempRoot;
            Factory = factory;
        }

        public TestDbContextFactory Factory { get; }

        public ILocalDataPathService DataPaths => new TestLocalDataPathService(_tempRoot);

        public static async Task<LegacyMigrationFixture> CreateAsync()
        {
            var tempRoot = Path.Combine(Path.GetTempPath(), "KanbanLegacyMigrationTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            var activeDatabasePath = Path.Combine(tempRoot, "kanban.db");
            var options = new DbContextOptionsBuilder<KanbanDbContext>()
                .UseSqlite($"Data Source={activeDatabasePath};Pooling=False")
                .Options;
            var factory = new TestDbContextFactory(options);
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.EnsureCreatedAsync();
            await SeedStarterBoardAsync(db);
            return new LegacyMigrationFixture(tempRoot, factory);
        }

        public async Task<string> CreateLegacyDatabaseAsync()
        {
            var path = Path.Combine(_tempRoot, "legacy.db");
            await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
            await connection.OpenAsync();

            await ExecuteAsync(connection, """
                CREATE TABLE tblBoards (
                    Id INTEGER PRIMARY KEY,
                    Name TEXT,
                    Notes TEXT
                );
                """);
            await ExecuteAsync(connection, """
                CREATE TABLE tblColumns (
                    Id INTEGER PRIMARY KEY,
                    BoardID INTEGER,
                    ColumnName TEXT,
                    Position INTEGER,
                    MaxTaskLimit INTEGER
                );
                """);
            await ExecuteAsync(connection, """
                CREATE TABLE tblTasks (
                    Id INTEGER PRIMARY KEY,
                    BoardID INTEGER,
                    DateCreated TEXT,
                    Title TEXT,
                    Description TEXT,
                    Category TEXT,
                    ColumnIndex INTEGER,
                    ColorKey TEXT,
                    Tags TEXT
                );
                """);
            await ExecuteAsync(connection, "INSERT INTO tblBoards (Id, Name, Notes) VALUES (10, 'GPT', 'Imported legacy board');");
            await ExecuteAsync(connection, "INSERT INTO tblColumns (Id, BoardID, ColumnName, Position, MaxTaskLimit) VALUES (20, 10, 'Backlog', 0, 10);");
            await ExecuteAsync(connection, """
                INSERT INTO tblTasks (Id, BoardID, DateCreated, Title, Description, Category, ColumnIndex, ColorKey, Tags)
                VALUES (30, 10, '2026-07-01T12:00:00-04:00', 'Legacy card', 'Imported legacy task', 'Backlog', 0, 'Low', 'migration');
                """);

            return path;
        }

        public ValueTask DisposeAsync()
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch
            {
                // Best-effort cleanup for temp files that may still be held by a failed test run.
            }

            return ValueTask.CompletedTask;
        }

        private static async Task SeedStarterBoardAsync(KanbanDbContext db)
        {
            var workspace = new WorkspaceEntity
            {
                Name = "My Workspace",
                Slug = "local-default"
            };
            db.Workspaces.Add(workspace);
            await db.SaveChangesAsync();

            var board = new BoardEntity
            {
                WorkspaceId = workspace.Id,
                Name = "Personal Tasks",
                Notes = "Your first local Kanban Tasker board."
            };
            db.Boards.Add(board);
            await db.SaveChangesAsync();

            db.Columns.AddRange(
                new ColumnEntity { BoardId = board.Id, ColumnName = "Backlog", Position = 0, MaxTaskLimit = 10 },
                new ColumnEntity { BoardId = board.Id, ColumnName = "Open", Position = 1, MaxTaskLimit = 10 });
            db.Tasks.AddRange(
                new TaskEntity
                {
                    BoardId = board.Id,
                    Title = "Add your first task",
                    Description = string.Empty,
                    Category = "Open",
                    ColorKey = "Medium",
                    Tags = "Getting Started"
                },
                new TaskEntity
                {
                    BoardId = board.Id,
                    Title = "Drag cards between columns",
                    Description = string.Empty,
                    Category = "In Progress",
                    ColorKey = "Low",
                    Tags = "Workflow"
                });
            await db.SaveChangesAsync();
        }

        private static async Task ExecuteAsync(SqliteConnection connection, string commandText)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = commandText;
            await command.ExecuteNonQueryAsync();
        }
    }

    private sealed class TestLocalDataPathService(string dataRoot) : ILocalDataPathService
    {
        public string DataRoot => dataRoot;
        public string TasksRoot => Path.Combine(dataRoot, "Tasks");
        public string CloudMigrationBackupsRoot => Path.Combine(dataRoot, "CloudMigrationBackups");
        public string CloudOffboardingBackupsRoot => Path.Combine(dataRoot, "CloudOffboardingBackups");
    }

    public sealed class TestDbContextFactory(DbContextOptions<KanbanDbContext> options) : IDbContextFactory<KanbanDbContext>
    {
        public Action? BeforeCreateContext { get; set; }

        public KanbanDbContext CreateDbContext()
        {
            BeforeCreateContext?.Invoke();
            return new(options);
        }

        public ValueTask<KanbanDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(CreateDbContext());
    }
}
