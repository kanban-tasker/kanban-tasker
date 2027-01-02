using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace KanbanTasker.DataAccess.LegacyMigration;

public sealed class LegacyKanbanMigrationService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    ILocalDataPathService? localDataPathService = null) : ILegacyKanbanMigrationService
{
    private readonly string _backupRoot = Path.Combine(
        localDataPathService?.DataRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KanbanTaskerCommunity"),
        "MigrationBackups");

    private readonly LegacyKanbanDatabaseReader _reader = new();

    // Community builds require explicit file selection for legacy imports.
    public IReadOnlyList<string> GetCandidatePaths() => [];

    public string? FindImportableLegacyDatabase() =>
        GetCandidatePaths().FirstOrDefault(IsLegacyDatabaseReadable);

    public bool IsLegacyDatabaseReadable(string path) => _reader.CanRead(path);

    public async Task<LegacyKanbanMigrationResult> ImportAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        var result = new LegacyKanbanMigrationResult { SourcePath = sourcePath };
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            result.Message = "Legacy database file was not found.";
            return result;
        }

        Directory.CreateDirectory(_backupRoot);
        var timestamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss");
        var legacyBackupPath = Path.Combine(_backupRoot, $"legacy-{timestamp}.db");

        try
        {
            BackupDatabase(sourcePath, legacyBackupPath);
            result.LegacyBackupPath = legacyBackupPath;
        }
        catch (Exception ex)
        {
            result.Message = $"Could not copy the legacy database before import: {ex.Message}";
            result.Warnings.Add(result.Message);
            return result;
        }

        LegacyKanbanDatabase legacyDatabase;
        try
        {
            legacyDatabase = _reader.Read(legacyBackupPath);
            result.FoundLegacyDatabase = true;
        }
        catch (Exception ex)
        {
            result.Message = $"Could not read the legacy database: {ex.Message}";
            result.Warnings.Add(result.Message);
            return result;
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        result.NewDatabaseBackupPath = TryBackupCurrentDatabase(db, timestamp, result.Warnings);
        if (string.IsNullOrWhiteSpace(result.NewDatabaseBackupPath))
        {
            result.Message = "Legacy import was not started because the current database could not be backed up. " +
                "No current data was changed. Check that the database and backup location are accessible, then try again.";
            return result;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var workspaceId = EnsureDefaultWorkspace(db);
            RemoveUnmodifiedSeedBoard(db);

            var boardIdMap = new Dictionary<int, int>();
            foreach (var legacyBoard in legacyDatabase.Boards)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var boardName = GetUniqueBoardName(db, workspaceId, Truncate(string.IsNullOrWhiteSpace(legacyBoard.Name) ? "Imported Board" : legacyBoard.Name.Trim(), 160));
                var board = legacyBoard.ToBoardEntity(boardName);
                board.WorkspaceId = workspaceId;
                board.Notes = Truncate(board.Notes, 2048);
                db.Boards.Add(board);
                await db.SaveChangesAsync(cancellationToken);
                boardIdMap[legacyBoard.Id] = board.Id;
                result.BoardsImported++;

                var legacyColumns = legacyDatabase.Columns
                    .Where(column => column.BoardId == legacyBoard.Id)
                    .OrderBy(column => column.Position)
                    .ThenBy(column => column.Id)
                    .ToList();

                if (legacyColumns.Count == 0)
                {
                    legacyColumns = CreateLegacyDefaultColumns(legacyBoard.Id);
                }

                var columnNameMap = AddColumns(db, legacyColumns, board.Id, result);
                AddTasks(db, legacyDatabase.Tasks.Where(task => task.BoardId == legacyBoard.Id), board.Id, columnNameMap, result);
                await db.SaveChangesAsync(cancellationToken);
            }

            UpsertTags(db, workspaceId);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            result.Success = true;
            result.Message = result.ToSummary();
        }
        catch (Exception ex)
        {
            await transaction.RollbackAsync(cancellationToken);
            result.Success = false;
            result.Message = $"Legacy import failed and no new data was changed: {ex.Message}";
            result.Warnings.Add(result.Message);
        }

        return result;
    }

    private static int EnsureDefaultWorkspace(KanbanDbContext db)
    {
        var workspace = db.Workspaces
            .OrderBy(item => item.Id)
            .FirstOrDefault();
        if (workspace == null)
        {
            workspace = new WorkspaceEntity
            {
                Name = "My Workspace",
                Slug = "local-default"
            };
            db.Workspaces.Add(workspace);
            db.SaveChanges();
        }

        var changed = false;
        foreach (var board in db.Boards.Where(item => item.WorkspaceId == null))
        {
            board.WorkspaceId = workspace.Id;
            changed = true;
        }

        foreach (var list in db.Lists.Where(item => item.WorkspaceId == null))
        {
            list.WorkspaceId = workspace.Id;
            changed = true;
        }

        foreach (var tag in db.Tags.Where(item => item.WorkspaceId == null))
        {
            tag.WorkspaceId = workspace.Id;
            changed = true;
        }

        if (changed)
        {
            db.SaveChanges();
        }

        return workspace.Id;
    }

    private static bool HasCompanion(string path)
    {
        try
        {
            File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    private static bool TryBackupStandaloneFile(string sourcePath, string backupPath)
    {
        // A closed WAL database may be on read-only media. Even SQLite's read-only mode
        // can create -shm and -wal companions. On Windows exclude writers before checking.
        if (!OperatingSystem.IsWindows()) return false;
        FileStream input;
        try
        {
            input = File.Open(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (IOException error) when (error.HResult == unchecked((int)0x80070020)) // Sharing violation
        {
            return false;
        }

        using (input)
        {
            if (HasCompanion(sourcePath + "-wal") || HasCompanion(sourcePath + "-journal") ||
                HasCompanion(sourcePath + "-shm")) return false;
            WriteSnapshot(backupPath, source: null, detached: input);
            return true;
        }
    }

    private static void BackupDatabase(string sourcePath, string backupPath)
    {
        if (TryBackupStandaloneFile(sourcePath, backupPath)) return;
        using var source = LegacyKanbanDatabaseReader.CreateReadOnlyConnection(sourcePath);
        source.Open();
        using var read = source.BeginTransaction(deferred: true);
        using var inspect = source.CreateCommand();
        inspect.Transaction = read;
        // Start the read before checking journal mode. A rollback-mode writer cannot change
        // the main file or switch to WAL while this shared lock protects the byte-for-byte copy.
        inspect.CommandText = "SELECT COUNT(*) FROM sqlite_schema";
        inspect.ExecuteScalar();
        inspect.CommandText = "PRAGMA journal_mode";
        if (inspect.ExecuteScalar() is "delete")
        {
            File.Copy(sourcePath, backupPath, overwrite: false);
            return;
        }

        // WAL can hold committed pages that have not reached the main database yet.
        WriteSnapshot(backupPath, source, detached: null);
    }

    private static void WriteSnapshot(string backupPath, SqliteConnection? source, FileStream? detached)
    {
        var stagingPath = Path.Combine(Path.GetDirectoryName(backupPath)!, $"{Guid.NewGuid():N}.tmp");
        var output = File.Open(stagingPath, FileMode.CreateNew);
        try
        {
            using (output)
            {
                detached?.CopyTo(output);
            }
            using (var target = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = stagingPath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString()))
            {
                target.Open();
                source?.BackupDatabase(target);
                // Read-only consumers should not need or create companion WAL files.
                using var command = target.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM sqlite_schema";
                command.ExecuteScalar();
                command.CommandText = "PRAGMA journal_mode=DELETE";
                if (command.ExecuteScalar() is not "delete")
                    throw new InvalidOperationException("The SQLite backup could not be made self-contained.");
            }

            File.Move(stagingPath, backupPath, overwrite: false);
        }
        catch
        {
            File.Delete(stagingPath);
            throw;
        }
    }

    private string TryBackupCurrentDatabase(KanbanDbContext db, string timestamp, List<string> warnings)
    {
        try
        {
            if (!db.Database.IsSqlite())
            {
                warnings.Add("Current database backup was skipped because the active provider is not SQLite.");
                return string.Empty;
            }

            var path = db.Database.GetDbConnection().DataSource;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                warnings.Add("Current database backup was skipped because the SQLite database file was not found.");
                return string.Empty;
            }

            var backupPath = Path.Combine(_backupRoot, $"kanban-tasker-before-legacy-import-{timestamp}.db");
            BackupDatabase(path, backupPath);
            return backupPath;
        }
        catch (Exception ex)
        {
            warnings.Add($"Current database backup failed: {ex.Message}");
            return string.Empty;
        }
    }

    private static void RemoveUnmodifiedSeedBoard(KanbanDbContext db)
    {
        var boards = db.Boards.Include(board => board.Tasks).ToList();
        if (boards.Count != 1)
        {
            return;
        }

        var board = boards[0];
        var seedTaskTitles = board.Tasks.Select(task => task.Title).OrderBy(title => title).ToList();
        var isSeed =
            board.Name == "Personal Tasks" &&
            board.Notes == "Your first local Kanban Tasker board." &&
            seedTaskTitles.SequenceEqual(["Add your first task", "Drag cards between columns"]);

        if (!isSeed)
        {
            return;
        }

        db.Columns.RemoveRange(db.Columns.Where(column => column.BoardId == board.Id));
        db.Boards.Remove(board);
        db.SaveChanges();
    }

    private static Dictionary<string, string> AddColumns(
        KanbanDbContext db,
        IReadOnlyList<LegacyColumn> legacyColumns,
        int boardId,
        LegacyKanbanMigrationResult result)
    {
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var legacyColumn in legacyColumns.Select((column, index) => new { column, index }))
        {
            var sourceName = string.IsNullOrWhiteSpace(legacyColumn.column.ColumnName) ? "Open" : legacyColumn.column.ColumnName.Trim();
            var name = GetUniqueColumnName(Truncate(sourceName, 48), usedNames);
            var entity = legacyColumn.column.ToColumnEntity(boardId, name, legacyColumn.index);
            db.Columns.Add(entity);
            result.ColumnsImported++;
            map[sourceName] = name;
        }

        return map;
    }

    private static void AddTasks(
        KanbanDbContext db,
        IEnumerable<LegacyTask> legacyTasks,
        int boardId,
        IReadOnlyDictionary<string, string> columnNameMap,
        LegacyKanbanMigrationResult result)
    {
        var nextIndexes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var legacyTask in legacyTasks.OrderBy(task => task.Category).ThenBy(task => task.ColumnIndex).ThenBy(task => task.Id))
        {
            try
            {
                var legacyCategory = string.IsNullOrWhiteSpace(legacyTask.Category) ? "Open" : legacyTask.Category.Trim();
                var category = columnNameMap.TryGetValue(legacyCategory, out var mappedCategory)
                    ? mappedCategory
                    : columnNameMap.Values.FirstOrDefault() ?? "Open";

                nextIndexes.TryGetValue(category, out var index);
                nextIndexes[category] = index + 1;

                var task = legacyTask.ToTaskEntity(boardId, category, index);
                task.Title = Truncate(task.Title, 240);
                task.Description = Truncate(task.Description, 8000);
                task.Category = Truncate(task.Category, 120);
                task.ColorKey = Truncate(task.ColorKey, 32);
                task.Tags = Truncate(task.Tags, 2000);
                db.Tasks.Add(task);
                result.TasksImported++;
            }
            catch (Exception ex)
            {
                result.RowsSkipped++;
                result.Warnings.Add($"Skipped legacy task {legacyTask.Id}: {ex.Message}");
            }
        }
    }

    private static void UpsertTags(KanbanDbContext db, int workspaceId)
    {
        var boardIds = db.Boards
            .Where(board => board.WorkspaceId == workspaceId)
            .Select(board => board.Id)
            .ToList();
        var existing = db.Tags
            .Where(tag => tag.WorkspaceId == workspaceId)
            .Select(tag => tag.NormalizedName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tags = db.Tasks
            .Where(task => boardIds.Contains(task.BoardId))
            .Select(task => task.Tags)
            .AsEnumerable()
            .SelectMany(tags => (tags ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var tag in tags)
        {
            var normalizedTag = tag.Trim().ToUpperInvariant();
            if (existing.Add(normalizedTag))
            {
                db.Tags.Add(new TaskTagEntity
                {
                    WorkspaceId = workspaceId,
                    Name = tag,
                    NormalizedName = normalizedTag,
                    ColorHex = string.Empty
                });
            }
        }
    }

    private static List<LegacyColumn> CreateLegacyDefaultColumns(int boardId) =>
    [
        new() { BoardId = boardId, ColumnName = "Backlog", Position = 0, MaxTaskLimit = 10 },
        new() { BoardId = boardId, ColumnName = "To Do", Position = 1, MaxTaskLimit = 10 },
        new() { BoardId = boardId, ColumnName = "In Progress", Position = 2, MaxTaskLimit = 10 },
        new() { BoardId = boardId, ColumnName = "Review", Position = 3, MaxTaskLimit = 10 },
        new() { BoardId = boardId, ColumnName = "Completed", Position = 4, MaxTaskLimit = 10 }
    ];

    private static string GetUniqueBoardName(KanbanDbContext db, int workspaceId, string requestedName)
    {
        var existing = db.Boards
            .Where(board => board.WorkspaceId == workspaceId)
            .Select(board => board.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains(requestedName))
        {
            return requestedName;
        }

        var baseName = Truncate($"{requestedName} (Imported)", 160);
        if (!existing.Contains(baseName))
        {
            return baseName;
        }

        for (var i = 2; ; i++)
        {
            var suffix = $" (Imported {i})";
            var maxBaseLength = Math.Max(1, 160 - suffix.Length);
            var candidate = $"{requestedName[..Math.Min(requestedName.Length, maxBaseLength)]}{suffix}";
            if (!existing.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    private static string GetUniqueColumnName(string requestedName, HashSet<string> usedNames)
    {
        if (usedNames.Add(requestedName))
        {
            return requestedName;
        }

        for (var i = 2; ; i++)
        {
            var suffix = $" {i}";
            var maxBaseLength = Math.Max(1, 48 - suffix.Length);
            var candidate = $"{requestedName[..Math.Min(requestedName.Length, maxBaseLength)]}{suffix}";
            if (usedNames.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private static string Truncate(string value, int maxLength) =>
        string.IsNullOrEmpty(value) || value.Length <= maxLength ? value : value[..maxLength];
}
