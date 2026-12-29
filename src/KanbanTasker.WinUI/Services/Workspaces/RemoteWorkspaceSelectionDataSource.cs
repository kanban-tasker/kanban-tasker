using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.Billing;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.WinUI.Services.Workspaces;

public sealed partial class RemoteWorkspaceSelectionDataSource(KanbanApiClient apiClient,
    IBackendSessionService? backendSession = null, IApiAccessTokenProvider? tokenProvider = null,
    BillingReadCooldownStore? readCooldown = null) : IWorkspaceSelectionDataSource, ICloudWorkspaceDiscoveryService, IClientWorkspacePageReader, IClientWorkspaceLookup, IWorkspaceInitialPageReader
{
    async Task<WorkspaceCatalogLoadResult> ICloudWorkspaceDiscoveryService.LoadAsync(CancellationToken cancellationToken, ClientBillingAccountContext? account)
    {
        try { return await LoadForAccountAsync(cancellationToken, account); }
        finally { VerifyDiscoveryOwner(account, cancellationToken); }
    }

    private async Task<WorkspaceCatalogLoadResult> LoadForAccountAsync(CancellationToken cancellationToken, ClientBillingAccountContext? account)
    {
        string? token;
        try { token = await GetDiscoveryTokenAsync(account, cancellationToken); }
        catch (UnauthorizedAccessException)
        {
            return WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.SignInRequired, SignInRequiredMessage);
        }
        catch (CloudEnvironmentAccessDeniedException)
        {
            return WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.EnvironmentAccessDenied, EnvironmentAccessDeniedMessage);
        }
        catch (CloudSessionRefreshUnavailableException)
        {
            return WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.Unavailable, CloudUnavailableMessage);
        }
        var (catalog, totalCount) = await ReadMigrationProbeAsync(cancellationToken, account, token);
        VerifyDiscoveryOwner(account, cancellationToken);
        if (!catalog.IsAvailable) return catalog;
        return await ReadMigrationCapacityAsync(catalog, totalCount, cancellationToken, account, token);
    }

    private async Task<(WorkspaceCatalogLoadResult Catalog, long TotalCount)> ReadMigrationProbeAsync(
        CancellationToken cancellationToken, ClientBillingAccountContext? account, string? token)
    {
        long totalCount = -1;
        try
        {
            var catalog = await ExecuteCatalogReadAsync(async () =>
            {
                var capabilities = await apiClient.GetPagingCapabilitiesAsync(cancellationToken, token);
                VerifyDiscoveryOwner(account, cancellationToken);
                if (capabilities is not { Version: 1 } || capabilities.Collections?.Contains("workspaces") != true)
                    throw new InvalidDataException("This backend does not support workspace migration discovery.");
                var page = await apiClient.GetWorkspacesPageAsync(new PageRequest { PageSize = 1 },
                    cancellationToken: cancellationToken, accountAccessToken: token,
                    filters: new DiscoveryPageFilters { Archive = "active" });
                VerifyDiscoveryOwner(account, cancellationToken);
                ValidateMigrationProbe(page);
                totalCount = page.TotalCount!.Value;
                // Migration prompts need existence, not a complete catalog or a client-selected import target.
                return page.Items;
            }, account, cancellationToken);
            return (catalog, totalCount);
        }
        catch (InvalidDataException)
        {
            return (WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.Unavailable,
                "Cloud migration availability could not be verified. Nothing has been moved. Refresh when the cloud service is available."), -1);
        }
    }

    private static void ValidateMigrationProbe(PageDto<WorkspaceDto> page)
    {
        if (page.TotalCount is not >= 0 || page.IsAnchoredWindow || string.IsNullOrWhiteSpace(page.CollectionVersion))
            throw new InvalidDataException("The workspace migration probe metadata is invalid.");
        if (page.Items is null || page.Items.Count != Math.Min(page.TotalCount.Value, 1))
            throw new InvalidDataException("The workspace migration probe row count is invalid.");
        if (page.Items.Count == 1 && (page.Items[0] is not { Id: > 0, ArchivedAt: null }))
            throw new InvalidDataException("The workspace migration probe row is invalid.");
        if (!HasValidMigrationProbeCursor(page))
            throw new InvalidDataException("The workspace migration probe cursor is invalid.");
    }

    private static bool HasValidMigrationProbeCursor(PageDto<WorkspaceDto> page) =>
        page.TotalCount > 1 ? !string.IsNullOrWhiteSpace(page.NextCursor) : page.NextCursor is null;

    private async Task<WorkspaceCatalogLoadResult> ReadMigrationCapacityAsync(
        WorkspaceCatalogLoadResult catalog, long totalCount, CancellationToken cancellationToken,
        ClientBillingAccountContext? account, string? token)
    {
        try
        {
            var capacity = await apiClient.GetWorkspaceImportCapacityAsync(cancellationToken, token);
            VerifyDiscoveryOwner(account, cancellationToken);
            if (!CanOfferImport(totalCount, capacity)) return WithoutMigrationCapability(catalog);
            return catalog with
            {
                CanReuseEmptyWorkspacesForImport = true
            };
        }
        catch (KanbanApiException ex) when (IsMigrationCapacityPolicyFailure(ex))
        {
            return MapMigrationCapacityPolicyFailure(catalog, ex);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            RecordCooldown(ex, account, cancellationToken);
            return WithoutMigrationCapability(catalog);
        }
        catch (Exception ex) when (IsMigrationCapacityUnavailable(ex, cancellationToken))
        {
            // Capacity is a separate capability check. An existing catalog can still be opened,
            // but no new move is offered until capacity has been verified.
            return WithoutMigrationCapability(catalog);
        }
    }

    private static bool IsMigrationCapacityPolicyFailure(KanbanApiException error) =>
        CloudEnvironmentAccessDeniedException.Matches(error)
        || error.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.PaymentRequired
            or HttpStatusCode.NotFound or HttpStatusCode.Forbidden;

    private WorkspaceCatalogLoadResult MapMigrationCapacityPolicyFailure(
        WorkspaceCatalogLoadResult catalog, KanbanApiException error)
    {
        if (CloudEnvironmentAccessDeniedException.Matches(error))
            return WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.EnvironmentAccessDenied, EnvironmentAccessDeniedMessage);
        return error.StatusCode switch
        {
            HttpStatusCode.Unauthorized => WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.SignInRequired, SignInRequiredMessage),
            HttpStatusCode.PaymentRequired => WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.AccessRequired, AccessRequiredMessage),
            // Older servers or migration-only policy denials can still open existing cloud data.
            _ => WithoutMigrationCapability(catalog)
        };
    }

    private static bool IsMigrationCapacityUnavailable(Exception error, CancellationToken cancellationToken) =>
        error is HttpRequestException or KanbanApiUnavailableException or CloudSessionRefreshUnavailableException or TimeoutException
        || error is OperationCanceledException and not ClientBillingAccountChangedException && !cancellationToken.IsCancellationRequested
        || error is KanbanApiException { StatusCode: { } status } && ((int)status >= 500 || status == HttpStatusCode.TooManyRequests);

    private void VerifyDiscoveryOwner(ClientBillingAccountContext? account, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (account is null) return;
        if (backendSession is null || account.AccountId is not int id)
            throw new ClientBillingAccountChangedException("The cloud account changed during workspace discovery.");
        try { backendSession.CommitAccountState(id, account.AuthenticationGeneration, () => { }); }
        catch (OperationCanceledException)
        {
            throw new ClientBillingAccountChangedException("The cloud account changed during workspace discovery.");
        }
    }

    private async Task<string?> GetDiscoveryTokenAsync(ClientBillingAccountContext? account, CancellationToken cancellationToken)
    {
        VerifyDiscoveryOwner(account, cancellationToken);
        if (account is null) return null;
        var token = tokenProvider is null ? null : await tokenProvider.GetAccessTokenAsync(cancellationToken);
        VerifyDiscoveryOwner(account, cancellationToken);
        if (string.IsNullOrWhiteSpace(token)) throw new UnauthorizedAccessException("Sign in before checking cloud workspaces.");
        return token;
    }

    private static bool CanOfferImport(long totalCount, WorkspaceImportCapacityDto capacity)
    {
        if (!HasConsistentCapacity(totalCount, capacity)) return false;
        // Other populated workspaces do not make an eligible empty destination unusable.
        // The migration preflight and server still verify total usage and the exact target.
        return capacity.ReusableWorkspaces > 0 || capacity.Workspaces == 0
            && capacity.Boards == 0 && capacity.Tasks == 0 && capacity.Lists == 0 && capacity.ListItems == 0;
    }

    private static bool HasConsistentCapacity(long totalCount, WorkspaceImportCapacityDto capacity) =>
        capacity.Workspaces == totalCount && capacity.ReusableWorkspaces >= 0
        && capacity.ReusableWorkspaces <= capacity.Workspaces && capacity.Boards >= 0
        && capacity.Tasks >= 0 && capacity.Lists >= 0 && capacity.ListItems >= 0;

    private static WorkspaceCatalogLoadResult WithoutMigrationCapability(WorkspaceCatalogLoadResult catalog) =>
        catalog.Workspaces.Count > 0 ? catalog : WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.Unavailable,
            "Cloud migration availability could not be verified. Nothing has been moved. Refresh when the cloud service is available.");

    private const string SignInRequiredMessage = "Sign in to use your cloud workspace.";
    private string AccessRequiredMessage => backendSession?.UsesServerSignIn == true
        ? CloudAccessMessages.ServerAccessRestricted
        : CloudAccessMessages.HostedAccessEnded;
    private const string EnvironmentAccessDeniedMessage = CloudEnvironmentAccessDeniedException.SafeMessage;
    private const string CloudUnavailableMessage = "Kanban Tasker could not reach the cloud service. Check your connection and try again.";
    private const string CloudThrottledMessage = "The server is temporarily limiting requests. Please wait before refreshing again.";
    private const string CloudTimeoutMessage = "Kanban Tasker cloud did not respond in time. Check your connection and try again.";

    public async Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(CancellationToken cancellationToken = default) =>
        await ExecuteCloudWorkspaceReadAsync(() => apiClient.GetWorkspacesAsync(cancellationToken));

    public Task<WorkspaceCatalogLoadResult> LoadInitialWorkspacesAsync(CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null)
        => LoadCatalogAsync(includeArchived: false, initialPageOnly: true, cancellationToken, account);

    public Task<WorkspaceCatalogLoadResult> LoadWorkspacesAsync(bool includeArchived, CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null)
        => LoadCatalogAsync(includeArchived, initialPageOnly: false, cancellationToken, account);

    private async Task<WorkspaceCatalogLoadResult> LoadCatalogAsync(bool includeArchived, bool initialPageOnly,
        CancellationToken cancellationToken, ClientBillingAccountContext? account)
    {
        if (account is null && backendSession is not null)
        {
            var generation = backendSession.AuthenticationGeneration;
            account = new(backendSession.GetRememberedUser()?.Id, generation);
        }
        if (backendSession is not null && account?.AccountId is null)
            return WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.SignInRequired, SignInRequiredMessage);
        try
        {
            if (initialPageOnly)
                return await ExecuteCatalogReadAsync(async () => (await ReadPageAsync(new(), new(), cancellationToken, account)).Items,
                    account, cancellationToken);
            var token = await GetDiscoveryTokenAsync(account, cancellationToken);
            return await LoadWorkspacesCoreAsync(includeArchived, cancellationToken, token, account);
        }
        catch (UnauthorizedAccessException)
        {
            return WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.SignInRequired, SignInRequiredMessage);
        }
        catch (CloudEnvironmentAccessDeniedException)
        {
            return WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.EnvironmentAccessDenied, EnvironmentAccessDeniedMessage);
        }
        catch (CloudSessionRefreshUnavailableException)
        {
            return WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.Unavailable, CloudUnavailableMessage);
        }
        finally { VerifyDiscoveryOwner(account, cancellationToken); }
    }

    private Task<WorkspaceCatalogLoadResult> LoadWorkspacesCoreAsync(bool includeArchived, CancellationToken cancellationToken,
        string? accountAccessToken, ClientBillingAccountContext? account)
        => ExecuteCatalogReadAsync(() => apiClient.GetWorkspacesAsync(cancellationToken, includeArchived, accountAccessToken),
            account, cancellationToken);

    private async Task<WorkspaceCatalogLoadResult> ExecuteCatalogReadAsync(Func<Task<IReadOnlyList<WorkspaceDto>>> read,
        ClientBillingAccountContext? account, CancellationToken cancellationToken)
    {
        VerifyDiscoveryOwner(account, cancellationToken);
        if (readCooldown?.Read(account?.AccountId) > DateTimeOffset.UtcNow)
        {
            return WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.Unavailable, CloudThrottledMessage);
        }

        try
        {
            var workspaces = await read();
            VerifyDiscoveryOwner(account, cancellationToken);
            return WorkspaceCatalogLoadResult.Available(workspaces);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            return WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.SignInRequired, SignInRequiredMessage);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            RecordCooldown(ex, account, cancellationToken);
            return WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.Unavailable, CloudThrottledMessage);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.PaymentRequired)
        {
            return WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.AccessRequired, AccessRequiredMessage);
        }
        catch (KanbanApiException ex) when (CloudEnvironmentAccessDeniedException.Matches(ex))
        {
            return WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.EnvironmentAccessDenied, EnvironmentAccessDeniedMessage);
        }
        catch (CloudSessionRefreshUnavailableException ex)
        {
            return WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.Unavailable, ex.Message);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            return WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.Unavailable, CloudUnavailableMessage);
        }
        catch (TimeoutException)
        {
            return WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.Unavailable, CloudTimeoutMessage);
        }
        catch (KanbanApiUnavailableException)
        {
            return WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.Unavailable, CloudUnavailableMessage);
        }
        catch (HttpRequestException)
        {
            return WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.Unavailable, CloudUnavailableMessage);
        }
    }

    private void RecordCooldown(KanbanApiException exception, ClientBillingAccountContext? account, CancellationToken cancellationToken)
    {
        VerifyDiscoveryOwner(account, cancellationToken);
        var delay = exception.RetryAfter is { } supplied && supplied > TimeSpan.Zero
            ? supplied : TimeSpan.FromSeconds(60);
        var boundedDelay = delay > TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : delay;
        readCooldown?.Save(account?.AccountId, DateTimeOffset.UtcNow + boundedDelay);
    }

    public async Task<WorkspaceDto?> SaveWorkspaceAsync(WorkspaceDto workspace, CancellationToken cancellationToken = default) =>
        await ExecuteCloudWorkspaceReadAsync(() => apiClient.SaveWorkspaceAsync(workspace, cancellationToken));

    private static async Task<T> ExecuteCloudWorkspaceReadAsync<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation();
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.PaymentRequired)
        {
            throw new CloudWorkspaceAccessRequiredException(ex.Message, ex);
        }
        catch (KanbanApiException ex) when (CloudEnvironmentAccessDeniedException.Matches(ex))
        {
            throw new CloudEnvironmentAccessDeniedException(ex);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            throw new CloudSessionRefreshUnavailableException(CloudUnavailableMessage, ex);
        }
        catch (TimeoutException ex)
        {
            throw new CloudSessionRefreshUnavailableException(CloudTimeoutMessage, ex);
        }
        catch (KanbanApiUnavailableException ex)
        {
            throw new CloudSessionRefreshUnavailableException(CloudUnavailableMessage, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new CloudSessionRefreshUnavailableException(CloudUnavailableMessage, ex);
        }
    }
}
