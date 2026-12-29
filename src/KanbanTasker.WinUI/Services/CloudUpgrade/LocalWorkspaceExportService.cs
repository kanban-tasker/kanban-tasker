using KanbanTasker.Shared.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.WinUI.Services.CloudUpgrade;

public sealed class LocalWorkspaceExportService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    Configuration.ClientEnvironmentOptions clientEnvironment)
{
    private readonly string _ownedAttachmentRoot = Path.GetFullPath(clientEnvironment.TasksRoot);

    public async Task<LocalCloudMigrationAnalysis> AnalyzeAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var activeWorkspaceIds = await db.Workspaces.AsNoTracking()
            .Where(workspace => workspace.ArchivedAt == null)
            .Select(workspace => workspace.Id)
            .ToListAsync(cancellationToken);
        var boardIds = await db.Boards.AsNoTracking()
            .Where(board =>
                board.WorkspaceId != null &&
                activeWorkspaceIds.Contains(board.WorkspaceId.Value) &&
                board.ArchivedAt == null)
            .Select(board => board.Id)
            .ToListAsync(cancellationToken);
        var listIds = await db.Lists.AsNoTracking()
            .Where(list =>
                list.WorkspaceId != null &&
                activeWorkspaceIds.Contains(list.WorkspaceId.Value) &&
                list.ArchivedAt == null)
            .Select(list => list.Id)
            .ToListAsync(cancellationToken);
        var taskIds = await db.Tasks.AsNoTracking()
            .Where(task =>
                boardIds.Contains(task.BoardId) &&
                !task.IsArchived &&
                task.ArchivedAt == null)
            .Select(task => task.Id)
            .ToListAsync(cancellationToken);

        return new LocalCloudMigrationAnalysis
        {
            WorkspaceCount = activeWorkspaceIds.Count,
            BoardCount = boardIds.Count,
            TaskCount = taskIds.Count,
            ListCount = listIds.Count,
            ListItemCount = await db.ListItems.AsNoTracking()
                .CountAsync(item => listIds.Contains(item.ListId) && item.ArchivedAt == null, cancellationToken),
            AttachmentCount = await (from attachment in db.Attachments.AsNoTracking()
                                     join task in db.Tasks on attachment.TaskId equals task.Id
                                     join board in db.Boards on task.BoardId equals board.Id
                                     where board.WorkspaceId != null && activeWorkspaceIds.Contains(board.WorkspaceId.Value)
                                         && attachment.DeletedAt == null && attachment.UploadStatus == "active"
                                     select attachment.Id).CountAsync(cancellationToken)
        };
    }

    public async Task<IReadOnlyList<WorkspaceImportRequestDto>> ExportActiveWorkspacesAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await ExportActiveWorkspacesAsync(db, cancellationToken);
    }

    internal async Task<IReadOnlyList<WorkspaceImportRequestDto>> ExportSnapshotAsync(string snapshotPath, CancellationToken cancellationToken = default)
    {
        var connection = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(snapshotPath), Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly, Pooling = false
        };
        await using var db = new KanbanDbContext(new DbContextOptionsBuilder<KanbanDbContext>().UseSqlite(connection.ToString()).Options);
        return await ExportActiveWorkspacesAsync(db, cancellationToken);
    }

    private static async Task<IReadOnlyList<WorkspaceImportRequestDto>> ExportActiveWorkspacesAsync(KanbanDbContext db, CancellationToken cancellationToken)
    {
        var workspaces = await db.Workspaces.AsNoTracking()
            .Where(workspace => workspace.ArchivedAt == null)
            .OrderBy(workspace => workspace.Name)
            .ToListAsync(cancellationToken);
        var exports = new List<WorkspaceImportRequestDto>();
        foreach (var workspace in workspaces)
        {
            exports.Add(await ExportWorkspaceAsync(db, workspace.Id, cancellationToken));
        }

        return exports;
    }

    public async Task ExportWorkspacePackageAsync(
        int workspaceId,
        string destinationPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var manifest = await ExportWorkspaceAsync(db, workspaceId, cancellationToken);
        // Source paths belong to this machine and must never travel in workspace.json.
        var sourcePaths = manifest.Attachments.ToDictionary(item => item.Id, item => item.StoragePath);
        foreach (var attachment in manifest.Attachments) attachment.StoragePath = string.Empty;
        var destination = Path.GetFullPath(destinationPath);
        var destinationDirectory = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException("Choose a valid export destination.");
        Directory.CreateDirectory(destinationDirectory);
        var staging = Path.Combine(destinationDirectory, $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, true))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
            {
                var manifestEntry = archive.CreateEntry("workspace.json", CompressionLevel.Optimal);
                await using (var manifestStream = manifestEntry.Open())
                {
                    await JsonSerializer.SerializeAsync(manifestStream, manifest, cancellationToken: cancellationToken);
                }

                await WorkspacePackageContents.WriteGuideAndTablesAsync(archive, manifest, cancellationToken);
                foreach (var attachment in manifest.Attachments.OrderBy(item => item.Id))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var sourcePath = ResolveOwnedAttachmentPath(sourcePaths[attachment.Id]);
                    if (!File.Exists(sourcePath))
                    {
                        throw new InvalidDataException($"Attachment {attachment.Id} is missing and the export was not created.");
                    }

                    await using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
                    var entry = archive.CreateEntry(WorkspacePackageContents.AttachmentPath(attachment), CompressionLevel.Optimal);
                    await using var output = entry.Open();
                    using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buffer = new byte[81920];
                    long copied = 0;
                    while (true)
                    {
                        var read = await input.ReadAsync(buffer, cancellationToken);
                        if (read == 0) break;
                        copied += read;
                        hasher.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    }

                    var hash = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
                    if (copied != attachment.SizeBytes ||
                        !string.Equals(hash, attachment.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"Attachment {attachment.Id} failed export integrity validation.");
                    }
                }
            }

            File.Move(staging, destination, overwrite: true);
        }
        finally
        {
            try { File.Delete(staging); } catch { }
        }
    }

    internal string ResolveOwnedAttachmentPath(string storagePath)
    {
        if (string.IsNullOrWhiteSpace(storagePath))
        {
            throw new InvalidDataException("An attachment has no local storage path and the export was not created.");
        }

        var sourcePath = Path.GetFullPath(storagePath);
        var rootWithSeparator = _ownedAttachmentRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        if (!sourcePath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("An attachment is outside Kanban Tasker's managed storage and the export was not created.");
        }

        return sourcePath;
    }

    private static async Task<WorkspaceImportRequestDto> ExportWorkspaceAsync(
        KanbanDbContext db,
        int workspaceId,
        CancellationToken cancellationToken)
    {
            var workspace = await db.Workspaces.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == workspaceId, cancellationToken)
                ?? throw new InvalidOperationException("Workspace not found.");
            var boards = await db.Boards.AsNoTracking()
                .Where(board => board.WorkspaceId == workspaceId)
                .OrderBy(board => board.Name)
                .ToListAsync(cancellationToken);
            var boardIds = boards.Select(board => board.Id).ToList();
            var tasks = await db.Tasks.AsNoTracking()
                .Include(task => task.Steps)
                .Include(task => task.ActivityEntries)
                .Include(task => task.NoteVersions)
                .Include(task => task.BlockingDependencies)
                .Where(task =>
                    boardIds.Contains(task.BoardId))
                .ToListAsync(cancellationToken);
            var taskIds = tasks.Select(task => task.Id).ToList();
            var lists = await db.Lists.AsNoTracking()
                .Where(list => list.WorkspaceId == workspaceId)
                .OrderBy(list => list.SortOrder)
                .ToListAsync(cancellationToken);
            var listIds = lists.Select(list => list.Id).ToList();
            var attachments = await db.Attachments.AsNoTracking()
                .Where(attachment =>
                    taskIds.Contains(attachment.TaskId) &&
                    attachment.DeletedAt == null &&
                    attachment.UploadStatus == "active")
                .OrderBy(attachment => attachment.TaskId)
                .ThenBy(attachment => attachment.FileName)
                .Select(attachment => new WorkspaceAttachmentExportDto
                {
                    Id = attachment.Id,
                    WorkspaceId = attachment.WorkspaceId,
                    TaskId = attachment.TaskId,
                    FileName = attachment.FileName,
                    OriginalFileName = attachment.OriginalFileName,
                    ContentType = attachment.ContentType,
                    SizeBytes = attachment.SizeBytes,
                    Sha256 = attachment.Sha256,
                    CreatedAt = attachment.CreatedAt,
                    StoragePath = attachment.StoragePath
                })
                .ToListAsync(cancellationToken);

            return new WorkspaceImportRequestDto
            {
                Workspace = new WorkspaceDto
                {
                    Id = workspace.Id,
                    Name = workspace.Name,
                    Description = workspace.Description,
                    Slug = workspace.Slug,
                    CreatedAt = workspace.CreatedAt,
                    ArchivedAt = workspace.ArchivedAt
                },
                Boards = boards.Select(board => board.ToDto(includeTasks: false)).ToList(),
                Columns = (await db.Columns.AsNoTracking()
                    .Where(column => boardIds.Contains(column.BoardId))
                    .OrderBy(column => column.BoardId)
                    .ThenBy(column => column.Position)
                    .ToListAsync(cancellationToken))
                    .Select(column => column.ToDto())
                    .ToList(),
                Tasks = tasks.Select(task => task.ToDto()).ToList(),
                Steps = tasks.SelectMany(task => task.Steps).OrderBy(step => step.TaskId).ThenBy(step => step.Position).Select(step => step.ToDto()).ToList(),
                ActivityEntries = tasks.SelectMany(task => task.ActivityEntries)
                    .Where(activity => activity.DeletedAt == null)
                    .OrderBy(activity => activity.TaskId)
                    .ThenByDescending(activity => activity.CreatedAt)
                    .Select(activity => activity.ToDto())
                    .ToList(),
                NoteVersions = tasks.SelectMany(task => task.NoteVersions).OrderBy(note => note.TaskId).ThenBy(note => note.Version).Select(note => note.ToDto()).ToList(),
                Dependencies = tasks.SelectMany(task => task.BlockingDependencies).Select(dependency => dependency.ToDto()).ToList(),
                Tags = (await db.Tags.AsNoTracking()
                    .Where(tag => tag.WorkspaceId == workspaceId)
                    .OrderBy(tag => tag.Name)
                    .ToListAsync(cancellationToken))
                    .Select(tag => tag.ToDto())
                    .ToList(),
                Lists = lists.Select(list => list.ToDto(includeItems: false)).ToList(),
                ListItems = (await db.ListItems.AsNoTracking()
                    .Where(item => listIds.Contains(item.ListId))
                    .OrderBy(item => item.ListId)
                    .ThenBy(item => item.SortOrder)
                    .ToListAsync(cancellationToken))
                    .Select(item => item.ToDto())
                    .ToList(),
                Attachments = attachments,
                AttachmentCount = attachments.Count
            };
    }
}
