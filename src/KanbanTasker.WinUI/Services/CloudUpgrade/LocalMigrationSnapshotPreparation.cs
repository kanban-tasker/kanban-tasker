using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.DataAccess.Database;
using KanbanTasker.Services.CloudMigration;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.CloudUpgrade;

public sealed class LocalMigrationSnapshotPreparation(LocalWorkspaceExportService exportService, CloudMigrationAttemptStore store)
{
    public async Task<CloudMigrationAttempt> PrepareAsync(string databasePath, int profileId, string apiOrigin, CancellationToken cancellationToken)
    {
        var attemptId = Guid.NewGuid();
        var archivePath = store.ResolveFile(attemptId, "database.db");
        Directory.CreateDirectory(Path.GetDirectoryName(archivePath)!);
        RequireDiskSpace(archivePath, checked(new FileInfo(databasePath).Length + WalSize(databasePath) + 16L * 1024 * 1024));
        var snapshot = await LocalMigrationDatabaseArchive.CreateAsync(databasePath, archivePath, cancellationToken);
        var exports = await exportService.ExportSnapshotAsync(archivePath, cancellationToken);
        foreach (var export in exports)
            if (WorkspaceImportFieldValidator.GetError(export) is { } fieldError)
                throw new InvalidDataException(fieldError);
        var attempt = new CloudMigrationAttempt
        {
            AttemptId = attemptId, Binding = new(profileId, apiOrigin, snapshot.DatabaseIdentity),
            DatabaseSnapshotFile = "database.db", DatabaseSnapshotSha256 = await HashFileAsync(archivePath, cancellationToken)
        };
        RequireDiskSpace(archivePath, RequiredPreparationBytes(exports, attempt));
        foreach (var workspace in exports)
        {
            var checkpoint = new CloudMigrationWorkspaceCheckpoint
            {
                LocalWorkspaceId = workspace.Workspace.Id,
                PayloadFile = $"workspace-{workspace.Workspace.Id}.json",
                PayloadSha256 = await WritePayloadAsync(attemptId, workspace, cancellationToken)
            };
            foreach (var attachment in workspace.Attachments)
                checkpoint.Attachments.Add(await PreserveAttachmentAsync(attemptId, workspace.Workspace.Id, attachment, cancellationToken));
            attempt.Workspaces.Add(checkpoint);
        }
        // No network mutation has occurred. Only fully preserved snapshots become retry authority.
        await store.SaveAsync(attempt, attempt.Binding, cancellationToken);
        return attempt;
    }

    private async Task<string> WritePayloadAsync(Guid attemptId, WorkspaceImportRequestDto workspace, CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(RecordsPayload(workspace), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await WriteFileAsync(store.ResolveFile(attemptId, $"workspace-{workspace.Workspace.Id}.json"), bytes, cancellationToken);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal static WorkspaceImportRequestDto RecordsPayload(WorkspaceImportRequestDto workspace) => new()
    {
        SchemaVersion = workspace.SchemaVersion, Workspace = workspace.Workspace,
        Boards = workspace.Boards, Columns = workspace.Columns, Tasks = workspace.Tasks,
        Steps = workspace.Steps, ActivityEntries = workspace.ActivityEntries, NoteVersions = workspace.NoteVersions,
        Dependencies = workspace.Dependencies, Tags = workspace.Tags, Lists = workspace.Lists,
        ListItems = workspace.ListItems, AttachmentCount = workspace.AttachmentCount, Attachments = []
    };

    internal static long RequiredPreparationBytes(IReadOnlyList<WorkspaceImportRequestDto> exports, CloudMigrationAttempt attempt)
    {
        var sizing = new CloudMigrationAttempt
        {
            AttemptId = attempt.AttemptId, Binding = attempt.Binding,
            DatabaseSnapshotFile = attempt.DatabaseSnapshotFile, DatabaseSnapshotSha256 = attempt.DatabaseSnapshotSha256
        };
        long bytes = 16L * 1024 * 1024;
        foreach (var workspace in exports)
        {
            bytes = checked(bytes + JsonSerializer.SerializeToUtf8Bytes(RecordsPayload(workspace), new JsonSerializerOptions(JsonSerializerDefaults.Web)).LongLength + 4096);
            var checkpoint = new CloudMigrationWorkspaceCheckpoint
            {
                LocalWorkspaceId = workspace.Workspace.Id, PayloadFile = $"workspace-{workspace.Workspace.Id}.json", PayloadSha256 = new string('0', 64)
            };
            foreach (var attachment in workspace.Attachments)
            {
                if (attachment.SizeBytes < 0) throw new InvalidDataException("A required attachment has an invalid size.");
                bytes = checked(bytes + attachment.SizeBytes + 4096);
                checkpoint.Attachments.Add(AttachmentCheckpoint(attempt.AttemptId, workspace.Workspace.Id, attachment, new string('0', 64)));
            }
            sizing.Workspaces.Add(checkpoint);
        }
        // Include both published and atomic temporary checkpoints, file allocation overhead,
        // and a margin. The SQLite backup already exists and is excluded from this remaining footprint.
        return checked(bytes + 2L * JsonSerializer.SerializeToUtf8Bytes(sizing, new JsonSerializerOptions(JsonSerializerDefaults.Web)).LongLength);
    }

    private async Task<CloudMigrationAttachmentCheckpoint> PreserveAttachmentAsync(Guid attemptId, int workspaceId, WorkspaceAttachmentExportDto attachment, CancellationToken cancellationToken)
    {
        var source = exportService.ResolveOwnedAttachmentPath(attachment.StoragePath);
        var file = $"attachment-{workspaceId}-{attachment.Id}.bin";
        var destination = store.ResolveFile(attemptId, file);
        await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
        await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            if (input.Length != attachment.SizeBytes)
                throw new InvalidDataException("A required attachment changed or is missing. Nothing has been uploaded.");
            await input.CopyToAsync(output, cancellationToken);
            await output.FlushAsync(cancellationToken);
            output.Flush(flushToDisk: true);
        }
        var hash = await HashFileAsync(destination, cancellationToken);
        if (!string.IsNullOrEmpty(attachment.Sha256) && !hash.Equals(attachment.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A required attachment failed its checksum check. Nothing has been uploaded.");
        return AttachmentCheckpoint(attemptId, workspaceId, attachment, hash);
    }

    private static CloudMigrationAttachmentCheckpoint AttachmentCheckpoint(Guid attemptId, int workspaceId, WorkspaceAttachmentExportDto attachment, string hash) => new()
        {
            LocalAttachmentId = attachment.Id, LocalTaskId = attachment.TaskId, File = $"attachment-{workspaceId}-{attachment.Id}.bin",
            FileName = string.IsNullOrWhiteSpace(attachment.OriginalFileName) ? attachment.FileName : attachment.OriginalFileName,
            ContentType = string.IsNullOrWhiteSpace(attachment.ContentType) ? "application/octet-stream" : attachment.ContentType,
            SizeBytes = attachment.SizeBytes, Sha256 = hash, ClientUploadId = $"migration:{attemptId:N}:{workspaceId}:{attachment.Id}"
        };

    private static async Task WriteFileAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await file.WriteAsync(bytes, cancellationToken);
        await file.FlushAsync(cancellationToken);
        file.Flush(flushToDisk: true);
    }

    internal static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var file = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancellationToken));
    }

    private static long WalSize(string path) => File.Exists(path + "-wal") ? new FileInfo(path + "-wal").Length : 0;

    private static void RequireDiskSpace(string destination, long required)
    {
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(destination))!);
        if (!drive.IsReady || drive.AvailableFreeSpace < required)
            throw new IOException("There is not enough disk space to preserve the local migration archive. Free space and try again; nothing has been uploaded.");
    }
}
