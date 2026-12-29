using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Api.Client;
using KanbanTasker.DataAccess.Database;
using KanbanTasker.Services.CloudMigration;
using KanbanTasker.Shared.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;

namespace KanbanTasker.WinUI.Services.CloudUpgrade;

/// <summary>App-scoped coordinator. Uploads only preserved, account-bound snapshots through receipt-aware APIs.</summary>
public sealed class LocalToCloudMigrationService(
    LocalWorkspaceExportService exportService,
    KanbanApiClient apiClient,
    ISettingsService settings,
    IConfiguration configuration,
    IClientBillingService billingService,
    Configuration.ClientEnvironmentOptions clientEnvironment,
    IBackendSessionService backendSession,
    IApiAccessTokenProvider tokenProvider) : ILocalToCloudMigrationService
{
    private readonly SemaphoreSlim _run = new(1, 1);
    private CloudMigrationAttemptStore Store => new(Path.Combine(clientEnvironment.CloudMigrationBackupsRoot, "durable"));
    private bool HasLegacyCheckpoint => !string.IsNullOrWhiteSpace(settings.Get("CloudMigration.ImportedLocalWorkspaceIds", string.Empty));

    public Task<LocalCloudMigrationAnalysis> AnalyzeAsync(CancellationToken cancellationToken = default) =>
        exportService.AnalyzeAsync(cancellationToken);

    public async Task<CloudMigrationRecovery> GetRecoveryAsync(int userProfileId, CancellationToken cancellationToken = default)
    {
        try
        {
            var attempt = await Store.ReadAsync(cancellationToken);
            if (attempt is null)
            {
                Store.RequireNoUnpublishedArchives();
                return HasLegacyCheckpoint
                    ? new(CloudMigrationRecoveryState.RecoveryRequired, "An older cloud move has unowned checkpoints. Preserve your local archive and request recovery before another upload.")
                    : new(CloudMigrationRecoveryState.None, string.Empty);
            }
            var identity = await LocalMigrationDatabaseArchive.ReadIdentityAsync(ResolveSqlitePath(), cancellationToken);
            var binding = new CloudMigrationBinding(userProfileId, apiClient.ApiOrigin, identity ?? Guid.Empty);
            if (attempt.Binding != binding)
                return attempt.Phase == CloudMigrationPhase.Completed
                    ? new(CloudMigrationRecoveryState.None, string.Empty)
                    : new(CloudMigrationRecoveryState.DifferentOwner, "A preserved cloud move belongs to a different account, environment or local database. It cannot be resumed or overwritten here.");
            return attempt.Phase == CloudMigrationPhase.Completed
                ? new(CloudMigrationRecoveryState.Completed, "Your preserved cloud move is complete.")
                : new(CloudMigrationRecoveryState.ResumeAvailable,
                    $"A cloud move from {attempt.CreatedAt:g} is preserved. {attempt.Workspaces.Count(item => item.Receipt is not null):N0} of {attempt.Workspaces.Count:N0} workspace receipts were saved. Resume verifies the server before retrying. Later local changes stay on this device and are not included.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            return new(CloudMigrationRecoveryState.RecoveryRequired, "The preserved cloud move could not be verified. Keep the local archive and request recovery; no new import will start.");
        }
    }

    public async Task<LocalCloudMigrationResult> UploadAsync(Func<CancellationToken, Task> cloudHandoff,
        IProgress<CloudMigrationProgress>? progress = null, CancellationToken cancellationToken = default,
        int? expectedUserProfileId = null, long? expectedAuthenticationGeneration = null)
    {
        var account = new ClientBillingAccountContext(
            expectedUserProfileId ?? backendSession.GetRememberedUser()?.Id ?? throw new UnauthorizedAccessException("Sign in before moving local data."),
            expectedAuthenticationGeneration ?? backendSession.AuthenticationGeneration);
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cancellationToken = operation.Token;
        bool IsCurrent() => account.AccountId == backendSession.GetRememberedUser()?.Id
            && account.AuthenticationGeneration == backendSession.AuthenticationGeneration;
        void VerifyOwner()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsCurrent()) throw new OperationCanceledException("The initiating cloud account changed during migration.");
        }
        async Task<string> GetOwnedTokenAsync(CancellationToken token)
        {
            VerifyOwner();
            var accessToken = await tokenProvider.GetAccessTokenAsync(token);
            VerifyOwner();
            return !string.IsNullOrWhiteSpace(accessToken) ? accessToken
                : throw new UnauthorizedAccessException("Sign in again to resume your preserved cloud move.");
        }
        void SessionChanged(object? sender, BackendSessionChangedEventArgs args)
        {
            if (IsCurrent()) return;
            try { operation.Cancel(); }
            catch (ObjectDisposedException) { /* A dispatched notification may outlive unsubscription. */ }
        }
        VerifyOwner();
        if (!await _run.WaitAsync(0, cancellationToken))
            throw new InvalidOperationException("A cloud move is already running in this app.");
        backendSession.SessionChanged += SessionChanged;
        CloudMigrationAttempt? attempt = null;
        try
        {
            progress?.Report(new(CloudMigrationPhase.CheckingAccess, "Checking account and cloud access", 0, 0));
            var user = await apiClient.GetCurrentUserAsync(cancellationToken, await GetOwnedTokenAsync(cancellationToken))
                ?? throw new UnauthorizedAccessException("Sign in before moving local data.");
            VerifyOwner();
            if (user.Id != account.AccountId)
                throw new OperationCanceledException("The initiating cloud account changed before migration preparation.");
            var store = Store;
            var databasePath = ResolveSqlitePath();
            await using (var preparationLease = store.AcquireTransferLease())
            {
                attempt = await store.ReadAsync(cancellationToken);
                if (attempt?.Phase == CloudMigrationPhase.Completed)
                {
                    var identity = await LocalMigrationDatabaseArchive.ReadIdentityAsync(databasePath, cancellationToken);
                    var binding = new CloudMigrationBinding(user.Id, apiClient.ApiOrigin, identity ?? Guid.Empty);
                    await store.ArchiveCompletedForNewBindingAsync(binding, cancellationToken);
                    attempt = await store.ReadAsync(cancellationToken);
                }
                if (attempt is null)
                {
                    store.RequireNoUnpublishedArchives();
                    if (HasLegacyCheckpoint)
                        throw new InvalidOperationException("An older unowned migration requires recovery review. Its checkpoints have not been cleared or reused.");
                    var snapshot = await billingService.RefreshCloudAsync(true, cancellationToken, account);
                    VerifyOwner();
                    var analysis = await AnalyzeAsync(cancellationToken);
                    if (analysis.WorkspaceCount == 0)
                        return new() { Message = "There is no active local workspace to move. Create a local workspace or use an existing cloud workspace. Nothing has been moved." };
                    var reason = CloudMigrationPreflight.GetBlockReason(analysis, snapshot, !backendSession.UsesServerSignIn);
                    if (reason is not null) return new() { Message = reason + " Nothing has been moved." };
                    progress?.Report(new(CloudMigrationPhase.PreservingLocalData, "Preserving local database and attachment files", 0, 0));
                    attempt = await new LocalMigrationSnapshotPreparation(exportService, store)
                        .PrepareAsync(databasePath, user.Id, apiClient.ApiOrigin, cancellationToken);
                }
            }
            var transport = new CloudMigrationApiTransport(apiClient, billingService, databasePath,
                Path.Combine(clientEnvironment.CloudMigrationBackupsRoot, "verification"), GetOwnedTokenAsync, account, !backendSession.UsesServerSignIn);
            async Task OwnedHandoff(CancellationToken token)
            {
                VerifyOwner();
                await cloudHandoff(token);
                VerifyOwner();
            }
            await new CloudMigrationTransfer(store, transport).RunAsync(attempt, OwnedHandoff, progress, cancellationToken);
            var archive = store.ResolveFile(attempt.AttemptId, attempt.DatabaseSnapshotFile);
            VerifyOwner();
            backendSession.CommitAccountState(account.AccountId!.Value, account.AuthenticationGeneration, () =>
            {
                settings.Set("CloudMigration.CompletedAt", attempt.CompletedAt!.Value.ToString("O"));
                settings.Set("CloudMigration.LocalArchivePath", archive);
            });
            return new()
            {
                Success = true, CompletedAt = attempt.CompletedAt, BackupPath = archive,
                Message = "Cloud workspace is ready. Every imported record and required attachment was verified. Your local archive is preserved; local changes made after the snapshot were not uploaded."
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            return new()
            {
                BackupPath = attempt is null ? string.Empty : Store.ResolveFile(attempt.AttemptId, attempt.DatabaseSnapshotFile),
                Message = attempt is null
                    ? "Preparation could not complete. No new workspace import was sent. Preserve any local archive and review the recovery status before trying again."
                    : "The cloud move could not be fully verified. Your original snapshot is preserved. Resume with the same account and environment; the server will be checked before any retry. Later local changes are not included."
            };
        }
        finally
        {
            backendSession.SessionChanged -= SessionChanged;
            _run.Release();
        }
    }

    private string ResolveSqlitePath()
    {
        var raw = configuration.GetConnectionString("SQLite")
            ?? throw new InvalidOperationException("The local SQLite database is not configured.");
        var connection = new SqliteConnectionStringBuilder(Environment.ExpandEnvironmentVariables(raw));
        if (string.IsNullOrWhiteSpace(connection.DataSource) || connection.DataSource == ":memory:")
            throw new InvalidOperationException("A durable local database is required for migration.");
        return Path.GetFullPath(connection.DataSource);
    }
}
