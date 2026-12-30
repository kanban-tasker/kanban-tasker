using KanbanTasker.Api.Client;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.CloudUpgrade;

public sealed class CloudToLocalOffboardingService(
    KanbanApiClient apiClient,
    LocalWorkspaceImportService importService,
    IWorkspaceDataModeService dataModeService,
    IWorkspaceSelectionService workspaceSelectionService,
    ISettingsService settings,
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IConfiguration configuration,
    Configuration.ClientEnvironmentOptions clientEnvironment,
    IBackendSessionService backendSession,
    IApiAccessTokenProvider tokenProvider,
    ILoggerService logger) : ICloudToLocalOffboardingService
{
    private sealed record AttemptSettings(string Prefix, string RecoveryKey, string StorePendingKey)
    {
        public string CompletedAt => Prefix + ".CompletedAt";
        public string BackupPath => Prefix + ".LocalBackupPath";
        public string ImportedIds => Prefix + ".ImportedLocalWorkspaceIds";
        public string PendingKey => RecoveryKey + ".PendingAttempt";
    }
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private sealed record CleanupRecovery(string Attempt, int[] WorkspaceIds, string[] Files, string BackupPath, bool StateRestorationFailed,
        bool ImportOutcomeUnknown = false);

    // One value is both the store-wide guard and its recovery metadata. A failed update
    // leaves the previous complete record intact; legacy unowned markers still fail closed.
    private void WritePendingRecovery(AttemptSettings attempt, CleanupRecovery recovery) =>
        settings.Set(attempt.StorePendingKey, JsonSerializer.Serialize(recovery));

    private AttemptSettings CreateAttemptSettings(int accountId)
    {
        var context = $"{configuration["Backend:BaseUrl"] ?? clientEnvironment.Name}|{clientEnvironment.ExpandedDataRoot}|{accountId}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(context)));
        var accountPrefix = $"CloudOffboarding.Account.{accountId}.{hash}";
        return new(accountPrefix + ".Attempt." + Guid.NewGuid().ToString("N"), accountPrefix + ".CleanupRequired", GetStorePendingKey());
    }

    private string GetStorePendingKey()
    {
        // Local rows share one store even after the cloud account or API origin changes.
        var storeContext = $"{clientEnvironment.ExpandedDataRoot}|{ResolveSqlitePath()}";
        var storeHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(storeContext)));
        return $"CloudOffboarding.Store.{storeHash}.PendingAttempt";
    }

    public CloudOffboardingRecovery? GetLocalRecovery()
    {
        if (HasUnownedLegacyMarkers()) return new("", false, 0,
            "An older local save has unowned checkpoints. Keep your local database, attachment files and safety backups; contact support for manual recovery. No data will be removed automatically.");
        var serialized = settings.Get<string?>(GetStorePendingKey(), null);
        if (string.IsNullOrEmpty(serialized)) return null;
        var token = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(serialized)));
        CleanupRecovery? recovery;
        try { recovery = JsonSerializer.Deserialize<CleanupRecovery>(serialized); }
        catch (JsonException) { recovery = null; }
        if (recovery is null || recovery.ImportOutcomeUnknown || recovery.StateRestorationFailed ||
            recovery.WorkspaceIds is null || recovery.WorkspaceIds.Any(id => id <= 0))
            return new(token, false, 0, "The interrupted local save cannot be identified safely. Keep your local database, attachment files and safety backups; contact support for manual recovery. Nothing will be guessed or removed.");
        return new(token, true, recovery.WorkspaceIds.Distinct().Count(),
            $"An interrupted cloud-to-local save needs recovery. Repair will first back up the current local database, then remove only the {recovery.WorkspaceIds.Distinct().Count()} recorded partial workspace(s). Changes to those partial workspaces remain in that backup. All attachment files and earlier backups are retained. Other local workspaces and cloud data are unchanged. You can then retry the move from cloud mode.");
    }

    public async Task<string> RepairLocalRecoveryAsync(string confirmationToken, CancellationToken cancellationToken = default)
    {
        if (!await _saveGate.WaitAsync(0, cancellationToken)) throw new InvalidOperationException("A local save or recovery is already running.");
        try
        {
            var information = GetLocalRecovery();
            if (information is not { CanRepair: true } || information.ConfirmationToken != confirmationToken)
                throw new InvalidOperationException("Recovery changed or requires manual assistance. Review its current details before continuing.");
            var key = GetStorePendingKey();
            var recovery = JsonSerializer.Deserialize<CleanupRecovery>(settings.Get<string>(key, ""))!;
            var backup = CreateSafetyBackup();
            if (string.IsNullOrWhiteSpace(backup)) throw new InvalidOperationException("The current local database could not be backed up. No recovery records were removed.");
            // Persist the safety-copy location before changing rows. Never delete files:
            // the recovery copy must still be able to resolve its attachment references.
            settings.Set(key + ".RecoveryBackup", backup);
            await CleanupImportedWorkspacesAsync(recovery.WorkspaceIds, cancellationToken);
            settings.Set<string?>(key, null);
            // This repair owns local rows, not the active account's catalog. Its caller
            // reconciles local selection only if the initiating UI session is still current.
            return $"Local recovery completed. Current local data was preserved in {backup}. Attachment files and earlier backups were retained. Cloud data was not changed.";
        }
        finally { _saveGate.Release(); }
    }

    public async Task<LocalCloudMigrationResult> SaveCloudWorkspacesLocallyAsync(CancellationToken cancellationToken = default, CloudOffboardingAccountContext? account = null)
    {
        if (!await _saveGate.WaitAsync(0, cancellationToken))
            throw new InvalidOperationException("A local save is already running. Wait for it to finish.");
        try { return await SaveOwnedAsync(cancellationToken, account); }
        finally { _saveGate.Release(); }
    }

    private async Task<LocalCloudMigrationResult> SaveOwnedAsync(CancellationToken cancellationToken, CloudOffboardingAccountContext? account)
    {
        var generation = account?.AuthenticationGeneration ?? backendSession.AuthenticationGeneration;
        account ??= new(backendSession.GetRememberedUser()?.Id ?? throw new InvalidOperationException("Sign in before saving cloud workspaces."), generation);
        var attemptSettings = CreateAttemptSettings(account.AccountId);
        if (HasUnownedLegacyMarkers() || !string.IsNullOrEmpty(settings.Get<string?>(attemptSettings.StorePendingKey, null)) ||
            settings.Get<CleanupRecovery?>(attemptSettings.RecoveryKey, null) is not null ||
            !string.IsNullOrEmpty(settings.Get<string?>(attemptSettings.PendingKey, null)))
            throw new InvalidOperationException("A previous local save needs cleanup recovery. Preserve its safety backup and request recovery before saving again.");
        if (dataModeService.CurrentMode != WorkspaceDataMode.Cloud)
            throw new InvalidOperationException("This device is already in local mode. No cloud records were imported again.");
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bool IsCurrent() => account.AccountId == backendSession.GetRememberedUser()?.Id
            && account.AuthenticationGeneration == backendSession.AuthenticationGeneration;
        void VerifyOwner()
        {
            operation.Token.ThrowIfCancellationRequested();
            if (!IsCurrent()) throw new OperationCanceledException("The cloud account changed while saving workspaces locally.");
        }
        void SessionChanged(object? sender, BackendSessionChangedEventArgs args)
        {
            if (IsCurrent()) return;
            try { operation.Cancel(); }
            catch (ObjectDisposedException) { /* An already-dispatched notification can outlive unsubscription. */ }
        }
        backendSession.SessionChanged += SessionChanged;
        try
        {
            async Task<string> GetOwnedTokenAsync()
            {
                VerifyOwner();
                var accessToken = await tokenProvider.GetAccessTokenAsync(operation.Token);
                VerifyOwner();
                if (string.IsNullOrWhiteSpace(accessToken)) throw new InvalidOperationException("Sign in again before saving cloud workspaces.");
                return accessToken;
            }
            void Commit(Action action) => backendSession.CommitAccountState(account.AccountId, account.AuthenticationGeneration, action);
            return await SaveCoreAsync(GetOwnedTokenAsync, VerifyOwner, IsCurrent, Commit, attemptSettings, operation.Token);
        }
        finally { backendSession.SessionChanged -= SessionChanged; }
    }

    private bool HasUnownedLegacyMarkers() =>
        new[] { "CloudOffboarding.CompletedAt", "CloudOffboarding.LocalBackupPath", "CloudOffboarding.ImportedLocalWorkspaceIds" }
            .Any(key => !string.IsNullOrEmpty(settings.Get<string?>(key, null)));

    private async Task<LocalCloudMigrationResult> SaveCoreAsync(Func<Task<string>> getOwnedToken, Action verifyOwner, Func<bool> isCurrent, Action<Action> commit, AttemptSettings attemptSettings, CancellationToken cancellationToken)
    {
        var exports = await apiClient.ExportOffboardingWorkspacesAsync(cancellationToken, await getOwnedToken());
        verifyOwner();
        var analysis = Analyze(exports);
        if (exports.Count == 0)
        {
            return new LocalCloudMigrationResult
            {
                Success = false,
                Analysis = analysis,
                Message = "No cloud workspaces were available to save locally."
            };
        }

        var backupPath = CreateSafetyBackup();
        var importedWorkspaceIds = new List<int>();
        var downloadedAttachmentPaths = new List<string>();
        void Checkpoint(bool unknownImport = false) => WritePendingRecovery(attemptSettings,
            new(attemptSettings.Prefix, importedWorkspaceIds.ToArray(), downloadedAttachmentPaths.ToArray(), backupPath, false, unknownImport));
        // Written before the first import. If a process stops before a later checkpoint,
        // the incomplete attempt still blocks reimport instead of guessing what committed.
        verifyOwner();
        Checkpoint(unknownImport: true);
        foreach (var workspace in exports)
        {
            WorkspaceImportResponseDto response;
            var importOutcomeUnknown = false;
            try
            {
                verifyOwner();
                if (importedWorkspaceIds.Count > 0) Checkpoint(unknownImport: true);
                verifyOwner();
                importOutcomeUnknown = true;
                response = await importService.ImportAsync(workspace, cancellationToken);
                importOutcomeUnknown = false;
                importedWorkspaceIds.Add(response.Workspace.Id);
                Checkpoint();
                verifyOwner();

                if (response.Counts.Boards != workspace.Boards.Count
                    || response.Counts.Tasks != workspace.Tasks.Count
                    || response.Counts.Lists != workspace.Lists.Count)
                {
                    var cleaned = await CleanupAttemptAsync(attemptSettings, importedWorkspaceIds, downloadedAttachmentPaths, backupPath);
                    return new LocalCloudMigrationResult
                    {
                        Success = false,
                        Analysis = analysis,
                        BackupPath = backupPath,
                        Message = "Local save stopped because record counts did not match."
                            + (cleaned ? " No imported records were retained." : " Local cleanup needs recovery; preserve the safety backup and request recovery before saving again.")
                    };
                }

                await DownloadAndImportAttachmentsAsync(workspace, response, downloadedAttachmentPaths, getOwnedToken, verifyOwner, () => Checkpoint(), cancellationToken);
                verifyOwner();
            }
            catch (OperationCanceledException)
            {
                await CleanupAttemptAsync(attemptSettings, importedWorkspaceIds, downloadedAttachmentPaths, backupPath,
                    importOutcomeUnknown: importOutcomeUnknown);
                throw;
            }
            catch (Exception ex)
            {
                var cleaned = await CleanupAttemptAsync(attemptSettings, importedWorkspaceIds, downloadedAttachmentPaths, backupPath,
                    importOutcomeUnknown: importOutcomeUnknown);
                return new LocalCloudMigrationResult
                {
                    Success = false,
                    Analysis = analysis,
                    BackupPath = backupPath,
                    Message = $"Local save could not be completed. {ex.Message}"
                        + (cleaned ? string.Empty : " Local cleanup needs recovery; preserve the safety backup.")
                };
            }
        }

        var previousMode = dataModeService.CurrentMode;
        var previousSelectionId = workspaceSelectionService.SelectedWorkspace?.Id;
        var previousCompletedAt = settings.Get<string?>(attemptSettings.CompletedAt, null);
        var previousBackupPath = settings.Get<string?>(attemptSettings.BackupPath, null);
        var previousImportedIds = settings.Get<string?>(attemptSettings.ImportedIds, null);
        var completedAt = DateTimeOffset.Now;
        var markersStarted = false;
        var changedMode = false;
        try
        {
            verifyOwner();
            changedMode = true;
            Task changeMode = Task.CompletedTask;
            commit(() => changeMode = dataModeService.SetModeAsync(WorkspaceDataMode.Local));
            await changeMode;
            verifyOwner();
            await workspaceSelectionService.InitializeAsync(force: true);
            verifyOwner();
            if (!workspaceSelectionService.IsLoaded || !string.IsNullOrWhiteSpace(workspaceSelectionService.StatusText))
                throw new InvalidOperationException("The saved local workspace could not be opened. Local save recovery is required.");
            var selected = workspaceSelectionService.Workspaces.FirstOrDefault(workspace => workspace.Id == importedWorkspaceIds.FirstOrDefault())
                ?? workspaceSelectionService.Workspaces.FirstOrDefault();
            if (selected is not null) await workspaceSelectionService.SelectWorkspaceAsync(selected);
            verifyOwner();
            commit(() =>
            {
                markersStarted = true;
                settings.Set(attemptSettings.BackupPath, backupPath);
                verifyOwner();
                settings.Set(attemptSettings.ImportedIds, string.Join(',', importedWorkspaceIds.OrderBy(id => id)));
                verifyOwner();
                settings.Set(attemptSettings.CompletedAt, completedAt.ToString("O"));
                verifyOwner();
                settings.Set<string?>(attemptSettings.PendingKey, null);
                settings.Set<string?>(attemptSettings.StorePendingKey, null);
            });
        }
        catch
        {
            var stateRestoreFailed = false;
            if (changedMode)
            {
                try
                {
                    Task restoreMode = Task.CompletedTask;
                    try { commit(() => restoreMode = dataModeService.SetModeAsync(previousMode)); }
                    catch (OperationCanceledException) when (!isCurrent()) { /* A replacement owns its own mode. */ }
                    await restoreMode;
                }
                catch { stateRestoreFailed = true; }
            }
            try
            {
                if (markersStarted)
                {
                    // Keys belong only to this account/environment/attempt.
                    settings.Set(attemptSettings.CompletedAt, previousCompletedAt);
                    settings.Set(attemptSettings.BackupPath, previousBackupPath);
                    settings.Set(attemptSettings.ImportedIds, previousImportedIds);
                }
            }
            catch { stateRestoreFailed = true; }
            // Cleanup must precede reloading the catalog, even when restoration fails.
            await CleanupAttemptAsync(attemptSettings, importedWorkspaceIds, downloadedAttachmentPaths, backupPath, stateRestoreFailed);
            if (changedMode)
            {
                try
                {
                    await workspaceSelectionService.InitializeAsync(force: true);
                    // Never restore an old selection into a replacement account.
                    if (isCurrent() && previousSelectionId is int id)
                    {
                        var previous = workspaceSelectionService.Workspaces.FirstOrDefault(workspace => workspace.Id == id);
                        if (previous is not null) await workspaceSelectionService.SelectWorkspaceAsync(previous);
                    }
                }
                catch { RecordCleanupRecovery(attemptSettings, [], [], backupPath, true); }
            }
            throw;
        }

        PruneCompletedAttemptMarkers(attemptSettings);
        return new LocalCloudMigrationResult
        {
            Success = true,
            Analysis = analysis,
            CompletedAt = completedAt,
            BackupPath = backupPath,
            Message = string.IsNullOrWhiteSpace(backupPath)
                ? $"Saved {analysis.WorkspaceCount:N0} cloud workspaces, {analysis.BoardCount:N0} boards, {analysis.TaskCount:N0} tasks, and {analysis.AttachmentCount:N0} attachments to this device. Local mode is active."
                : $"Saved {analysis.WorkspaceCount:N0} cloud workspaces, {analysis.BoardCount:N0} boards, {analysis.TaskCount:N0} tasks, and {analysis.AttachmentCount:N0} attachments to this device. Local mode is active. Previous local data was saved as a safety copy."
        };
    }

    private async Task DownloadAndImportAttachmentsAsync(
        WorkspaceImportRequestDto exportedWorkspace,
        WorkspaceImportResponseDto importResponse,
        ICollection<string> downloadedAttachmentPaths,
        Func<Task<string>> getOwnedToken,
        Action verifyOwner,
        Action checkpoint,
        CancellationToken cancellationToken)
    {
        if (exportedWorkspace.Attachments.Count == 0)
        {
            return;
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        foreach (var attachment in exportedWorkspace.Attachments)
        {
            verifyOwner();
            if (!importResponse.Mappings.Tasks.TryGetValue(attachment.TaskId, out var localTaskId))
            {
                throw new InvalidOperationException($"Attachment {attachment.Id} could not be mapped to a local task.");
            }

            var task = await db.Tasks.AsNoTracking()
                .Where(item => item.Id == localTaskId)
                .Select(item => new { item.Id, item.Title })
                .SingleAsync(cancellationToken);
            var fileName = NormalizeFileName(string.IsNullOrWhiteSpace(attachment.OriginalFileName)
                ? attachment.FileName
                : attachment.OriginalFileName);
            var attachmentFolder = Path.Combine(GetTaskFolder(task.Id, task.Title), "Attachments");
            Directory.CreateDirectory(attachmentFolder);
            var localPath = Path.Combine(attachmentFolder, $"{Guid.NewGuid():N}_{fileName}");
            downloadedAttachmentPaths.Add(localPath);
            checkpoint();

            await using (var destination = File.Create(localPath))
            {
                verifyOwner();
                await apiClient.DownloadOffboardingAttachmentAsync(attachment.Id, destination, cancellationToken, await getOwnedToken());
            }
            verifyOwner();

            var info = new FileInfo(localPath);
            var sha256 = await ComputeSha256Async(localPath, cancellationToken);
            if (info.Length != attachment.SizeBytes || !string.Equals(sha256, attachment.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Attachment {attachment.Id} failed download integrity validation.");
            verifyOwner();
            var localAttachment = new TaskAttachmentEntity
            {
                WorkspaceId = importResponse.Workspace.Id,
                TaskId = localTaskId,
                FileName = fileName,
                OriginalFileName = fileName,
                ContentType = string.IsNullOrWhiteSpace(attachment.ContentType)
                    ? "application/octet-stream"
                    : attachment.ContentType,
                SizeBytes = info.Length,
                Sha256 = sha256,
                StorageProvider = "local",
                StoragePath = localPath,
                UploadStatus = "active",
                ClientUploadId = $"cloud-offboarding:{attachment.Id}",
                CreatedAt = attachment.CreatedAt == default ? DateTimeOffset.Now : attachment.CreatedAt
            };
            db.Attachments.Add(localAttachment);
            await db.SaveChangesAsync(cancellationToken);
            importResponse.Mappings.Attachments[attachment.Id] = localAttachment.Id;
        }
    }

    private Task CleanupImportedWorkspacesAsync(
        IReadOnlyCollection<int> importedWorkspaceIds,
        CancellationToken cancellationToken) =>
        KanbanTasker.DataAccess.Services.LocalWorkspaceImportRollback.RemoveAsync(
            dbContextFactory, importedWorkspaceIds, cancellationToken);

    private async Task<bool> CleanupAttemptAsync(AttemptSettings attempt, IReadOnlyCollection<int> workspaceIds,
        IEnumerable<string> paths, string backupPath, bool stateRestoreFailed = false, bool importOutcomeUnknown = false)
    {
        var databaseCleanupFailed = false;
        string[] remainingFiles;
        try { await CleanupImportedWorkspacesAsync(workspaceIds, CancellationToken.None); }
        catch { databaseCleanupFailed = true; }
        finally { remainingFiles = DeleteFilesBestEffort(paths); }
        if (!databaseCleanupFailed && remainingFiles.Length == 0 && !stateRestoreFailed && !importOutcomeUnknown)
        {
            try
            {
                settings.Set<string?>(attempt.PendingKey, null);
                settings.Set<string?>(attempt.StorePendingKey, null);
                PruneCompletedAttemptMarkers(attempt);
                return true;
            }
            catch { stateRestoreFailed = true; }
        }
        RecordCleanupRecovery(attempt, databaseCleanupFailed ? workspaceIds.ToArray() : [], remainingFiles, backupPath, stateRestoreFailed, importOutcomeUnknown);
        return false;
    }

    private void PruneCompletedAttemptMarkers(AttemptSettings attempt)
    {
        // Safety backup files are retained. Completed attempt metadata is not read for recovery.
        foreach (var key in new[] { attempt.CompletedAt, attempt.ImportedIds, attempt.BackupPath })
        {
            try { settings.Set<string?>(key, null); }
            catch { /* Metadata pruning must not undo an already completed local handoff. */ }
        }
    }

    private void RecordCleanupRecovery(AttemptSettings attempt, int[] workspaceIds, string[] files, string backupPath, bool stateRestoreFailed,
        bool importOutcomeUnknown = false)
    {
        try
        {
            var serialized = settings.Get<string?>(attempt.StorePendingKey, null);
            var previous = serialized is null ? null : JsonSerializer.Deserialize<CleanupRecovery>(serialized);
            WritePendingRecovery(attempt, new CleanupRecovery(attempt.Prefix,
                (previous?.WorkspaceIds ?? []).Concat(workspaceIds).Distinct().ToArray(),
                (previous?.Files ?? []).Concat(files).Distinct().ToArray(), backupPath,
                stateRestoreFailed || previous?.StateRestorationFailed == true,
                importOutcomeUnknown || previous?.ImportOutcomeUnknown == true));
        }
        catch
        {
            try { logger.Error("Offboarding cleanup recovery could not be recorded. Preserve the local safety backup."); }
            catch { /* Logging must not replace the original operation failure. */ }
        }
        try { logger.Warn("Offboarding cleanup requires recovery. The original operation failure is retained; preserve the local safety backup."); }
        catch { /* Logging must not replace the original operation failure. */ }
    }

    private static string[] DeleteFilesBestEffort(IEnumerable<string> paths)
    {
        var remaining = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                remaining.Add(path);
            }
        }
        return remaining.ToArray();
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private string GetTaskFolder(int taskId, string title)
    {
        var safeTitle = string.Join("_", (title.Length == 0 ? "Untitled" : title).Split(Path.GetInvalidFileNameChars()));
        return Path.Combine(clientEnvironment.TasksRoot, $"{taskId}_{safeTitle}");
    }

    private static string NormalizeFileName(string fileName)
    {
        fileName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return "attachment";
        }

        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            fileName = fileName.Replace(invalid, '_');
        }

        return fileName.Length > 260 ? fileName[..260] : fileName;
    }

    private static LocalCloudMigrationAnalysis Analyze(IReadOnlyList<WorkspaceImportRequestDto> exports) => new()
    {
        WorkspaceCount = exports.Count,
        BoardCount = exports.Sum(item => item.Boards.Count),
        TaskCount = exports.Sum(item => item.Tasks.Count),
        ListCount = exports.Sum(item => item.Lists.Count),
        ListItemCount = exports.Sum(item => item.ListItems.Count),
        AttachmentCount = exports.Sum(item => item.AttachmentCount)
    };

    private string CreateSafetyBackup()
    {
        var sourcePath = ResolveSqlitePath();
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            return string.Empty;
        }

        var backupDirectory = clientEnvironment.CloudOffboardingBackupsRoot;
        Directory.CreateDirectory(backupDirectory);
        var backupPath = Path.Combine(backupDirectory, $"kanban-tasker-before-cloud-offboarding-{DateTimeOffset.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.db");
        using var source = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = sourcePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        using var destination = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = backupPath, Pooling = false }.ToString());
        source.Open();
        destination.Open();
        source.BackupDatabase(destination);
        return backupPath;
    }

    private string ResolveSqlitePath()
    {
        var connectionString = configuration.GetConnectionString("SQLite") ?? $"Data Source=%LOCALAPPDATA%\\{PackageDefaults.DataFolder}\\kanban-tasker.db";
        var expanded = Environment.ExpandEnvironmentVariables(connectionString);
        return new SqliteConnectionStringBuilder(expanded).DataSource;
    }
}
