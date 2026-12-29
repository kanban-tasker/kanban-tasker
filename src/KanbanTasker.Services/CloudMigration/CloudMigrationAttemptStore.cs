using System.Security.Cryptography;
using System.Text.Json;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Services.CloudMigration;

/// <summary>Atomic local checkpoint persistence. Payloads are immutable, hash-checked files beside the checkpoint.</summary>
public sealed class CloudMigrationAttemptStore(string rootDirectory)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    // The app has one active migration. Queue local checkpoint users rather than making
    // them race the cross-process file lease and starve a waiting writer on a busy disk.
    private static readonly SemaphoreSlim CheckpointQueue = new(1, 1);
    private readonly string _root = Path.GetFullPath(rootDirectory);
    private string CheckpointPath => Path.Combine(_root, "pending-attempt.json");

    public async Task<CloudMigrationAttempt?> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(_root)) return null;
        await using var lease = await AcquireCheckpointLeaseAsync(cancellationToken);
        return await ReadCoreAsync(cancellationToken);
    }

    private async Task<CloudMigrationAttempt?> ReadCoreAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(CheckpointPath)) return null;
        await using var stream = File.OpenRead(CheckpointPath);
        try
        {
            var attempt = await JsonSerializer.DeserializeAsync<CloudMigrationAttempt>(stream, JsonOptions, cancellationToken)
                ?? throw new InvalidDataException("The saved migration attempt is empty. Recovery requires review.");
            Validate(attempt);
            return attempt;
        }
        catch (JsonException)
        {
            throw new InvalidDataException("The saved migration attempt could not be read. Preserve the archive and request recovery.");
        }
    }

    public async Task SaveAsync(CloudMigrationAttempt attempt, CloudMigrationBinding currentBinding, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(attempt);
        RequireBinding(attempt, currentBinding);
        Directory.CreateDirectory(_root);
        // A second process cannot replace a checkpoint while the first is validating and publishing it.
        await using var lease = await AcquireCheckpointLeaseAsync(cancellationToken);
        var prior = await ReadCoreAsync(cancellationToken);
        if (prior is not null && (prior.AttemptId != attempt.AttemptId || prior.Binding != attempt.Binding))
            throw new InvalidOperationException("A different migration attempt is already preserved. It cannot be overwritten.");
        if (attempt.Revision != (prior?.Revision ?? 0))
            throw new InvalidOperationException("The migration checkpoint changed in another operation. Reload it before resuming.");
        if (prior is not null) RequireUnchangedSnapshot(prior, attempt);
        var previousRevision = attempt.Revision;
        attempt.Revision = checked(previousRevision + 1);
        var temporary = Path.Combine(_root, $"checkpoint-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, attempt, JsonOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            System.IO.File.Move(temporary, CheckpointPath, overwrite: true);
        }
        catch
        {
            attempt.Revision = previousRevision;
            throw;
        }
        finally
        {
            if (System.IO.File.Exists(temporary)) System.IO.File.Delete(temporary);
        }
    }

    public static void RequireBinding(CloudMigrationAttempt attempt, CloudMigrationBinding currentBinding)
    {
        if (attempt.Binding != currentBinding)
            throw new InvalidOperationException("Resume requires the original Kanban account, server environment and local database.");
    }

    public async Task ArchiveCompletedForNewBindingAsync(CloudMigrationBinding currentBinding, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_root);
        await using var lease = await AcquireCheckpointLeaseAsync(cancellationToken);
        var prior = await ReadCoreAsync(cancellationToken);
        if (prior is null || prior.Binding == currentBinding) return;
        if (prior.Phase != CloudMigrationPhase.Completed)
            throw new InvalidOperationException("A pending migration belongs to another account. It cannot be replaced.");
        // Preserve the completed receipt/checkpoint alongside its immutable files before a new attempt.
        var archive = ResolveFile(prior.AttemptId, "completed-attempt.json");
        Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
        cancellationToken.ThrowIfCancellationRequested();
        File.Move(CheckpointPath, archive, overwrite: false);
    }

    public FileStream AcquireTransferLease()
    {
        Directory.CreateDirectory(_root);
        return new FileStream(Path.Combine(_root, "transfer.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private async Task<CheckpointLease> AcquireCheckpointLeaseAsync(CancellationToken cancellationToken)
    {
        await CheckpointQueue.WaitAsync(cancellationToken);
        try
        {
            return new CheckpointLease(await AcquireCheckpointFileLeaseAsync(cancellationToken));
        }
        catch
        {
            CheckpointQueue.Release();
            throw;
        }
    }

    private sealed class CheckpointLease(FileStream file) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try { await file.DisposeAsync(); }
            finally { CheckpointQueue.Release(); }
        }
    }

    private async Task<FileStream> AcquireCheckpointFileLeaseAsync(CancellationToken cancellationToken)
    {
        var waiting = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(Path.Combine(_root, "checkpoint.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 11 or 32 or 33 && waiting.Elapsed < TimeSpan.FromSeconds(2))
            {
                // Only transient sharing/lock contention is retried; permission and disk failures propagate.
                await Task.Delay(20, cancellationToken);
            }
        }
    }

    public void RequireNoUnpublishedArchives()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var directory in Directory.EnumerateDirectories(_root))
        {
            if (Guid.TryParseExact(Path.GetFileName(directory), "N", out _) &&
                !File.Exists(Path.Combine(directory, "completed-attempt.json")))
                throw new InvalidDataException("An interrupted preparation archive is preserved. Stay local and request recovery review before another move; no additional archive or upload was created.");
        }
    }

    public async Task VerifyFileAsync(Guid attemptId, string file, string expectedSha256, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(ResolveFile(attemptId, file));
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        if (!Convert.ToHexString(hash).Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A preserved migration file changed. Recovery stopped without uploading it.");
    }

    public async Task<byte[]> ReadVerifiedFileAsync(Guid attemptId, string file, string expectedSha256, CancellationToken cancellationToken = default)
    {
        var bytes = await System.IO.File.ReadAllBytesAsync(ResolveFile(attemptId, file), cancellationToken);
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A preserved migration file changed. Recovery stopped without uploading it.");
        return bytes;
    }

    public string ResolveFile(Guid attemptId, string file)
    {
        if (attemptId == Guid.Empty || string.IsNullOrWhiteSpace(file) || Path.GetFileName(file) != file ||
            file is "." or ".." || file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("A migration archive path is invalid.");
        return Path.Combine(_root, attemptId.ToString("N"), file);
    }

    private static void Validate(CloudMigrationAttempt attempt)
    {
        if (attempt.Version != 1 || attempt.AttemptId == Guid.Empty || attempt.Binding is null ||
            attempt.Binding.UserProfileId <= 0 || attempt.Binding.LocalDatabaseIdentity == Guid.Empty ||
            !Uri.TryCreate(attempt.Binding.ApiOrigin, UriKind.Absolute, out var origin) ||
            origin.GetLeftPart(UriPartial.Authority) != attempt.Binding.ApiOrigin || !string.IsNullOrEmpty(origin.UserInfo) ||
            (origin.Scheme != Uri.UriSchemeHttps && !(origin.Scheme == Uri.UriSchemeHttp && origin.IsLoopback)) ||
            !Enum.IsDefined(attempt.Phase) || attempt.Workspaces is null || attempt.Workspaces.Count == 0)
            throw new InvalidDataException("The saved migration ownership or version is invalid. Recovery requires review.");
        if (attempt.Revision < 0 || attempt.Workspaces.Any(workspace => workspace is null || workspace.OperationId == Guid.Empty || workspace.LocalWorkspaceId <= 0 || workspace.Attachments is null) ||
            attempt.Workspaces.Select(workspace => workspace.OperationId).Distinct().Count() != attempt.Workspaces.Count ||
            attempt.Workspaces.Select(workspace => workspace.LocalWorkspaceId).Distinct().Count() != attempt.Workspaces.Count)
            throw new InvalidDataException("The saved workspace operation identities are ambiguous.");
        foreach (var workspace in attempt.Workspaces)
        {
            if (workspace.Attachments.Any(item => item is null || item.LocalAttachmentId <= 0 || item.LocalTaskId <= 0 || item.SizeBytes < 0 || string.IsNullOrWhiteSpace(item.ClientUploadId)) ||
                workspace.Attachments.Select(item => item.LocalAttachmentId).Distinct().Count() != workspace.Attachments.Count ||
                workspace.Attachments.Select(item => item.ClientUploadId).Distinct().Count() != workspace.Attachments.Count)
                throw new InvalidDataException("The saved attachment identities are ambiguous.");
            if (workspace.Receipt is { } receipt && (receipt.OperationId != workspace.OperationId || receipt.Result?.Workspace?.Id is not > 0))
                throw new InvalidDataException("The saved import receipt does not match its operation.");
        }
        if ((attempt.Phase == CloudMigrationPhase.Completed) != (attempt.CompletedAt is not null) ||
            attempt.Phase == CloudMigrationPhase.Completed && attempt.Workspaces.Any(workspace => workspace.Receipt is null || workspace.Attachments.Any(item => item.VerifiedCloudAttachmentId is not > 0)))
            throw new InvalidDataException("The saved migration completion is incomplete or inconsistent.");
    }

    private static void RequireUnchangedSnapshot(CloudMigrationAttempt prior, CloudMigrationAttempt next)
    {
        // Retry authority cannot be rewritten to point at new exports after any checkpoint exists.
        static string Snapshot(CloudMigrationAttempt item) => JsonSerializer.Serialize(new
        {
            item.CreatedAt, item.DatabaseSnapshotFile, item.DatabaseSnapshotSha256,
            Workspaces = item.Workspaces.Select(workspace => new
            {
                workspace.LocalWorkspaceId, workspace.OperationId, workspace.PayloadFile, workspace.PayloadSha256,
                Attachments = workspace.Attachments.Select(attachment => new
                {
                    attachment.LocalAttachmentId, attachment.LocalTaskId, attachment.File, attachment.FileName,
                    attachment.ContentType, attachment.SizeBytes, attachment.Sha256, attachment.ClientUploadId
                })
            })
        });
        if (Snapshot(prior) != Snapshot(next))
            throw new InvalidOperationException("A preserved migration snapshot cannot be replaced. Resume its original files.");
        if (prior.CompletedAt is not null && (next.CompletedAt != prior.CompletedAt || next.Phase != CloudMigrationPhase.Completed))
            throw new InvalidOperationException("A completed migration cannot be reopened for import.");
        foreach (var workspace in prior.Workspaces.Where(item => item.Receipt is not null))
        {
            var replacement = next.Workspaces.Single(item => item.OperationId == workspace.OperationId);
            if (!CloudMigrationReceiptEquality.Equivalent(workspace.Receipt, replacement.Receipt))
                throw new InvalidOperationException("A completed import receipt cannot be removed or replaced.");
        }
        foreach (var workspace in prior.Workspaces)
        foreach (var attachment in workspace.Attachments.Where(item => item.VerifiedCloudAttachmentId is not null))
        {
            var replacement = next.Workspaces.Single(item => item.OperationId == workspace.OperationId).Attachments.Single(item => item.LocalAttachmentId == attachment.LocalAttachmentId);
            if (replacement.VerifiedCloudAttachmentId != attachment.VerifiedCloudAttachmentId)
                throw new InvalidOperationException("A verified attachment identity cannot be removed or replaced.");
        }
    }
}
