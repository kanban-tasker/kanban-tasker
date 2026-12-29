using System.Globalization;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Email;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Application.Security;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KanbanTasker.Application.Account;

public sealed partial class AccountDeletionService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    ICurrentUserAccessor currentUserAccessor,
    IBillingGateway billingGateway,
    IAttachmentBlobDeletionQueue blobDeletionQueue,
    ITransactionalEmailOutbox transactionalEmailOutbox,
    IAccountSecurityRequestContextAccessor accountSecurityRequestContextAccessor,
    IAccountSecurityAuditWriter accountSecurityAuditWriter,
    IAppleTokenRevocationService? appleTokenRevocationService,
    ILogger<AccountDeletionService> logger,
    IAppleDeletionReauthorizationGrantService? appleDeletionReauthorizationGrants = null) : IAccountDeletionLocalWorkflow
{
    private const string ConfirmationText = "DELETE";
    private const string AccountDeletionProvider = "kanban";
    private const string AppleRevokeMissingAuthorizationCodeWarningCode = "apple_revoke_missing_authorization_code";
    private const string AppleRevokeNotConfiguredWarningCode = "apple_revoke_not_configured";
    private const string AppleRevokeFailedWarningCode = "apple_revoke_failed";

    public async Task<AccountDeletionSummaryDto> GetSummaryAsync(CancellationToken cancellationToken = default)
    {
        var user = await GetCurrentUserProfileAsync(cancellationToken);
        var counts = await GetCountsAsync(user.Id, cancellationToken);
        var billing = await GetBillingStatusOrNullAsync(user.Id, cancellationToken);

        return new AccountDeletionSummaryDto(
            CanDelete: true,
            ConfirmationText,
            LinkedIdentityCount: counts.LinkedIdentityCount,
            ConnectedMicrosoftTodoCount: counts.ConnectedMicrosoftTodoCount,
            WorkspaceCount: counts.WorkspaceCount,
            SoleMemberWorkspaceCount: counts.SoleMemberWorkspaceCount,
            SharedWorkspaceCount: counts.SharedWorkspaceCount,
            BoardCount: counts.BoardCount,
            TaskCount: counts.TaskCount,
            ListCount: counts.ListCount,
            BillingProvider: billing?.Provider,
            BillingManagementMode: GetManagementMode(billing),
            BillingSubscriptionStatus: billing?.SubscriptionStatus,
            BillingCanCancelSubscription: billing?.Provider is "stripe" or "paypal" &&
                                          billing.SubscriptionStatus is "active" or "trialing" or "past_due" or "unpaid",
            BillingRequiresExternalSubscriptionManagement: IsExternallyManagedStoreSubscription(billing?.Provider),
            ExternalSubscriptionManagementMessage: GetExternalSubscriptionManagementMessage(billing?.Provider),
            DeletedData: BuildDeletedDataList(counts),
            RetainedData: BuildRetainedDataList(billing));
    }

    public async Task<AccountDeletionResultDto> DeleteAsync(
        AccountDeletionRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(request.Confirmation, ConfirmationText, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Type {ConfirmationText} to confirm account deletion.");
        }

        var currentUser = currentUserAccessor.GetCurrentUser();
        var user = await GetCurrentUserProfileOrNullAsync(currentUser, cancellationToken);
        if (user == null)
        {
            if (currentUser.UserProfileId is { } deletedUserProfileId &&
                await FindDeletedUserProfileAsync(deletedUserProfileId, cancellationToken) != null)
            {
                await RecordAlreadyDeletedAuditBestEffortAsync(currentUser, deletedUserProfileId, cancellationToken);
                return new AccountDeletionResultDto(
                    true,
                    "Account was already deleted. Cloud data and sign-in state were previously removed from Kanban Tasker.",
                    null,
                    []);
            }

            throw new KeyNotFoundException("Kanban account was not found.");
        }

        if (user.DeletionRequestedAt is not null)
            throw new AccountDeletionPendingException();

        var counts = await GetCountsAsync(user.Id, cancellationToken);
        var billing = await GetBillingStatusOrNullAsync(user.Id, cancellationToken);
        var deletionEmail = user.Email;
        var deletionDisplayName = user.DisplayName;
        var deletionUserProfileId = user.Id;
        var requestContext = accountSecurityRequestContextAccessor.Capture();
        var deletionCorrelationId = $"account_deletion:{user.Id}:{Guid.NewGuid():N}";
        await accountSecurityAuditWriter.RecordAsync(
            CreateDeletionSecurityEvent(
                user.Id,
                AccountSecurityEventNames.AccountDeletionRequested,
                AccountSecurityEventNames.ResultSuccess,
                deletionEmail,
                requestContext,
                $"{deletionCorrelationId}:requested",
                BuildDeletionMetadata(
                    "requested",
                    counts,
                    billing,
                    null,
                    [])),
            cancellationToken);

        var linkedAppleIdentities = await GetAppleIdentitiesAsync(user.Id, cancellationToken);
        var hasAppleIdentity = linkedAppleIdentities.Count > 0;
        var appleAuthorizationCode = request.AppleAuthorizationCode;
        var appleAuthorizationCodeClient = request.AppleAuthorizationCodeClient;
        IReadOnlyList<AppleTokenRevocationIdentity> expectedAppleIdentities = linkedAppleIdentities;
        if (hasAppleIdentity && !string.IsNullOrWhiteSpace(request.AppleReauthorizationGrant))
        {
            if (!string.IsNullOrWhiteSpace(request.AppleAuthorizationCode))
            {
                throw new AppleDeletionReauthorizationException(
                    "Supply either an Apple reauthorization grant or an Apple authorization code, not both.");
            }

            if (appleDeletionReauthorizationGrants == null)
            {
                throw new AppleDeletionReauthorizationException(
                    "Apple deletion reauthorization is unavailable in this environment.");
            }

            var authorization = await appleDeletionReauthorizationGrants.ConsumeAsync(
                user.Id,
                currentUser.SessionKey ?? string.Empty,
                request.AppleReauthorizationGrant,
                cancellationToken);
            appleAuthorizationCode = authorization.AuthorizationCode;
            appleAuthorizationCodeClient = authorization.AuthorizationCodeClient;
            expectedAppleIdentities = [authorization.ExpectedIdentity];
        }

        BillingAccountDeletionResultDto billingResult;
        try
        {
            billingResult = await billingGateway.DeleteAccountAsync(
                user.Id.ToString(),
                new BillingAccountDeletionRequestDto(
                    user.Id.ToString(),
                    "user",
                    "user_account_deletion",
                    user.Email),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            await RecordFailedAuditBestEffortAsync(
                user.Id,
                deletionEmail,
                requestContext,
                deletionCorrelationId,
                counts,
                billing,
                "billing_delete_failed",
                cancellationToken);
            throw;
        }

        var warnings = billingResult.Warnings.ToList();
        var warningCodes = new List<string>(billingResult.WarningCodes ?? []);
        if (hasAppleIdentity)
        {
            if (string.IsNullOrWhiteSpace(appleAuthorizationCode))
            {
                AddWarning(
                    warnings,
                    warningCodes,
                    "Sign in with Apple token revocation was not attempted because no recent Apple authorization code was supplied.",
                    AppleRevokeMissingAuthorizationCodeWarningCode);
            }
            else if (appleTokenRevocationService == null)
            {
                AddWarning(
                    warnings,
                    warningCodes,
                    "Sign in with Apple token revocation was not attempted because Apple revocation is not configured.",
                    AppleRevokeNotConfiguredWarningCode);
            }
            else
            {
                try
                {
                    var revoked = await appleTokenRevocationService.RevokeAuthorizationCodeAsync(
                        new AppleTokenRevocationRequest(
                            appleAuthorizationCode,
                            appleAuthorizationCodeClient,
                            expectedAppleIdentities),
                        cancellationToken);
                    if (!revoked)
                    {
                        AddWarning(
                            warnings,
                            warningCodes,
                            "Sign in with Apple token revocation could not be completed, but account deletion continued.",
                            AppleRevokeFailedWarningCode);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(
                        "Sign in with Apple token revocation failed during account deletion. ErrorType={ErrorType}",
                        ex.GetType().FullName);
                    AddWarning(
                        warnings,
                        warningCodes,
                        "Sign in with Apple token revocation could not be completed, but account deletion continued.",
                        AppleRevokeFailedWarningCode);
                }
            }
        }

        var completedAuditEvent = CreateDeletionSecurityEvent(
            user.Id,
            AccountSecurityEventNames.AccountDeletionCompleted,
            AccountSecurityEventNames.ResultSuccess,
            deletionEmail,
            requestContext,
            $"{deletionCorrelationId}:completed",
            BuildDeletionMetadata(
                "completed",
                counts,
                billing,
                billingResult,
                warningCodes));

        try
        {
            await DeleteKanbanDataAsync(
                user.Id,
                counts,
                billing,
                billingResult,
                warningCodes,
                warnings.Count,
                completedAuditEvent,
                new TransactionalEmailRequest(
                    TransactionalEmailTemplate.AccountDeleted,
                    deletionEmail,
                    deletionDisplayName,
                    deletionUserProfileId,
                    $"account_deleted:{deletionUserProfileId}"),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            await RecordFailedAuditBestEffortAsync(
                user.Id,
                deletionEmail,
                requestContext,
                deletionCorrelationId,
                counts,
                billing,
                "local_delete_failed",
                cancellationToken);
            throw;
        }

        logger.LogInformation(
            "Deleted Kanban account. SoleWorkspaces={SoleWorkspaceCount}; SharedWorkspaces={SharedWorkspaceCount}; Boards={BoardCount}; Tasks={TaskCount}; BillingProvider={BillingProvider}; Warnings={WarningCount}",
            counts.SoleMemberWorkspaceCount,
            counts.SharedWorkspaceCount,
            counts.BoardCount,
            counts.TaskCount,
            billing?.Provider ?? "none",
            warnings.Count);

        return new AccountDeletionResultDto(
            true,
            "Account deleted. Cloud data and sign-in state were removed from Kanban Tasker.",
            billingResult,
            warnings,
            warningCodes);
    }

    private async Task<UserProfileEntity> GetCurrentUserProfileAsync(CancellationToken cancellationToken)
    {
        var currentUser = currentUserAccessor.GetCurrentUser();
        var user = await GetCurrentUserProfileOrNullAsync(currentUser, cancellationToken);
        return user ?? throw new KeyNotFoundException("Kanban account was not found.");
    }

    private static bool IsExternallyManagedStoreSubscription(string? provider) =>
        provider is not null &&
        (provider.Equals("apple", StringComparison.OrdinalIgnoreCase) ||
         provider.Equals("google_play", StringComparison.OrdinalIgnoreCase));

    private static string? GetExternalSubscriptionManagementMessage(string? provider)
    {
        if (string.Equals(provider, "apple", StringComparison.OrdinalIgnoreCase))
        {
            return "Apple App Store subscriptions must be managed in Apple account settings. Deleting your Kanban account does not cancel App Store billing.";
        }

        return string.Equals(provider, "google_play", StringComparison.OrdinalIgnoreCase)
            ? "Google Play subscriptions must be managed in Google Play. Deleting your Kanban account does not cancel Google Play billing."
            : null;
    }

    private async Task<UserProfileEntity?> GetCurrentUserProfileOrNullAsync(CurrentUser currentUser, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return currentUser.UserProfileId is { } id
            ? await db.UserProfiles.SingleOrDefaultAsync(item => item.Id == id, cancellationToken)
            : await db.UserProfiles.SingleOrDefaultAsync(
                item => item.Provider == currentUser.Provider && item.SubjectId == currentUser.SubjectId,
                cancellationToken);
    }

    private async Task<DeletedUserProfileEntity?> FindDeletedUserProfileAsync(int userProfileId, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.DeletedUserProfiles.SingleOrDefaultAsync(item => item.UserProfileId == userProfileId, cancellationToken);
    }

    private async Task<AccountDeletionCounts> GetCountsAsync(int userProfileId, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var workspaceIds = await db.WorkspaceMembers
            .Where(member => member.UserProfileId == userProfileId)
            .Select(member => member.WorkspaceId)
            .ToListAsync(cancellationToken);

        var memberCounts = workspaceIds.Count == 0
            ? new Dictionary<int, int>()
            : await db.WorkspaceMembers
                .Where(member => workspaceIds.Contains(member.WorkspaceId))
                .GroupBy(member => member.WorkspaceId)
                .Select(group => new { WorkspaceId = group.Key, Count = group.Count() })
                .ToDictionaryAsync(item => item.WorkspaceId, item => item.Count, cancellationToken);

        var soleWorkspaceIds = memberCounts
            .Where(pair => pair.Value <= 1)
            .Select(pair => pair.Key)
            .ToList();

        return new AccountDeletionCounts(
            LinkedIdentityCount: await db.UserIdentities.CountAsync(identity => identity.UserProfileId == userProfileId, cancellationToken),
            ConnectedMicrosoftTodoCount: await db.MicrosoftTodoConnections.CountAsync(connection => connection.UserProfileId == userProfileId && connection.RevokedAt == null, cancellationToken),
            WorkspaceCount: workspaceIds.Count,
            SoleMemberWorkspaceCount: soleWorkspaceIds.Count,
            SharedWorkspaceCount: workspaceIds.Count - soleWorkspaceIds.Count,
            BoardCount: soleWorkspaceIds.Count == 0 ? 0 : await db.Boards.CountAsync(board => board.WorkspaceId != null && soleWorkspaceIds.Contains(board.WorkspaceId.Value), cancellationToken),
            TaskCount: soleWorkspaceIds.Count == 0 ? 0 : await db.Tasks.CountAsync(task => task.Board != null && task.Board.WorkspaceId != null && soleWorkspaceIds.Contains(task.Board.WorkspaceId.Value), cancellationToken),
            ListCount: soleWorkspaceIds.Count == 0 ? 0 : await db.Lists.CountAsync(list => list.WorkspaceId != null && soleWorkspaceIds.Contains(list.WorkspaceId.Value), cancellationToken));
    }

    private async Task<BillingStatus?> GetBillingStatusOrNullAsync(int userProfileId, CancellationToken cancellationToken)
    {
        if (!billingGateway.IsEnabled)
        {
            return null;
        }

        return await billingGateway.GetStatusAsync(userProfileId.ToString(), true, cancellationToken);
    }

    private async Task<IReadOnlyList<AppleTokenRevocationIdentity>> GetAppleIdentitiesAsync(
        int userProfileId,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.UserIdentities
            .AsNoTracking()
            .Where(identity => identity.UserProfileId == userProfileId &&
                               identity.Provider == "apple")
            .OrderBy(identity => identity.Id)
            .Select(identity => new AppleTokenRevocationIdentity(identity.Issuer, identity.Subject))
            .ToListAsync(cancellationToken);
    }

    private async Task DeleteKanbanDataAsync(
        int userProfileId,
        AccountDeletionCounts counts,
        BillingStatus? billing,
        BillingAccountDeletionResultDto billingDeletionResult,
        IReadOnlyCollection<string> warningCodes,
        int warningCount,
        AccountSecurityAuditEvent completedAuditEvent,
        TransactionalEmailRequest completionEmail,
        CancellationToken cancellationToken,
        AccountDeletionLocalRequest? ownership = null)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        // Import and quota-increasing mutations hold this same profile lock. Read the
        // deletion set only after acquiring it so newly committed work cannot be orphaned.
        await using var transaction = await ProfileMutationLock.BeginAsync(db, userProfileId, cancellationToken);

        if (ownership is not null)
        {
            if (await AccountDeletionOwnership.LockAsync(db, ownership.OperationId, ownership.AttemptToken, cancellationToken) != 1
                || !await AccountDeletionOwnership.Owned(db, ownership.OperationId, ownership.AttemptToken)
                    .AnyAsync(operation => operation.UserProfileId == userProfileId && operation.Stage == "local_deletion_pending", cancellationToken))
                throw new AccountDeletionOwnershipLostException();
        }

        if (await db.AiAccountingOperations.AnyAsync(operation => operation.UserProfileId == userProfileId
                && operation.Status != "completed" && operation.Status != "released", cancellationToken)
            || await db.BillingCacheMutations.AnyAsync(operation => operation.UserProfileId == userProfileId
                && operation.Kind != "Deletion", cancellationToken))
            throw new AccountDeletionPendingException();

        await QueueOwnedExportDeletionAsync(db, userProfileId, cancellationToken);

        var workspaceIds = await db.WorkspaceMembers
            .Where(member => member.UserProfileId == userProfileId)
            .Select(member => member.WorkspaceId)
            .ToListAsync(cancellationToken);
        var memberCounts = workspaceIds.Count == 0
            ? new Dictionary<int, int>()
            : await db.WorkspaceMembers
                .Where(member => workspaceIds.Contains(member.WorkspaceId))
                .GroupBy(member => member.WorkspaceId)
                .Select(group => new { WorkspaceId = group.Key, Count = group.Count() })
                .ToDictionaryAsync(item => item.WorkspaceId, item => item.Count, cancellationToken);
        var soleWorkspaceIds = memberCounts
            .Where(pair => pair.Value <= 1)
            .Select(pair => pair.Key)
            .ToList();
        var sharedWorkspaceIds = workspaceIds.Except(soleWorkspaceIds).ToList();

        // Private direct replies are removable; independent accounting recovery must survive deletion.
        await db.AiDirectChatOperations.Where(operation => operation.UserProfileId == userProfileId
                || soleWorkspaceIds.Contains(operation.WorkspaceId))
            .ExecuteDeleteAsync(cancellationToken);

        if (soleWorkspaceIds.Count > 0)
        {
            var taskIds = await db.Tasks
                .Where(task => task.Board != null &&
                               task.Board.WorkspaceId != null &&
                               soleWorkspaceIds.Contains(task.Board.WorkspaceId.Value))
                .Select(task => task.Id)
                .ToListAsync(cancellationToken);
            if (taskIds.Count > 0)
            {
                var dependencies = await db.Dependencies
                    .Where(dependency => taskIds.Contains(dependency.BlockingTaskId) || taskIds.Contains(dependency.BlockedTaskId))
                    .ToListAsync(cancellationToken);
                db.Dependencies.RemoveRange(dependencies);
                await db.SaveChangesAsync(cancellationToken);
            }
        }

        if (sharedWorkspaceIds.Count > 0)
        {
            var sharedMemberships = await db.WorkspaceMembers
                .Where(member => member.UserProfileId == userProfileId && sharedWorkspaceIds.Contains(member.WorkspaceId))
                .ToListAsync(cancellationToken);
            db.WorkspaceMembers.RemoveRange(sharedMemberships);
        }

        var feedbackBlobRows = await db.UserFeedbackAttachments.AsNoTracking()
            .Where(attachment => attachment.Feedback.UserProfileId == userProfileId)
            .Select(attachment => new { attachment.BlobName, attachment.StagedBlobName })
            .ToListAsync(cancellationToken);
        foreach (var blobName in feedbackBlobRows
                     .SelectMany(item => new[] { item.BlobName, item.StagedBlobName })
                     .Where(name => !string.IsNullOrWhiteSpace(name))
                     .Distinct(StringComparer.Ordinal))
        {
            await blobDeletionQueue.EnqueueAsync(db, blobName, null, "account_deletion_feedback", cancellationToken);
        }

        if (soleWorkspaceIds.Count > 0)
        {
            var deletedBlobNames = await db.Attachments.AsNoTracking()
                .Where(attachment =>
                    soleWorkspaceIds.Contains(attachment.WorkspaceId) &&
                    attachment.StorageProvider == "azure_blob" &&
                    attachment.BlobName != string.Empty)
                .Select(attachment => attachment.BlobName)
                .Distinct()
                .ToListAsync(cancellationToken);

            foreach (var blobName in deletedBlobNames)
            {
                await blobDeletionQueue.EnqueueAsync(
                    db,
                    blobName,
                    null,
                    "account_deletion",
                    cancellationToken);
            }

            // Workspace ownership is restrictive even though task deletion cascades.
            // Remove attachment rows first; blob cleanup and this removal commit together.
            await db.Attachments.Where(attachment => soleWorkspaceIds.Contains(attachment.WorkspaceId))
                .ExecuteDeleteAsync(cancellationToken);

            var workspaces = await db.Workspaces
                .Where(workspace => soleWorkspaceIds.Contains(workspace.Id))
                .ToListAsync(cancellationToken);
            db.Workspaces.RemoveRange(workspaces);
        }

        var todoEmails = await db.MicrosoftTodoConnections
            .Where(connection => connection.UserProfileId == userProfileId)
            .Select(connection => connection.Email)
            .Distinct()
            .ToListAsync(cancellationToken);

        var unambiguousLegacyTodoEmails = todoEmails.Count == 0
            ? new List<string>()
            : await db.MicrosoftTodoConnections
                .Where(connection => todoEmails.Contains(connection.Email))
                .GroupBy(connection => connection.Email)
                .Where(group => group.Count() == 1 && group.Any(connection => connection.UserProfileId == userProfileId))
                .Select(group => group.Key)
                .ToListAsync(cancellationToken);

        var cachedTodoTasks = await db.MicrosoftTodoTasks
            .Where(task => task.UserProfileId == userProfileId ||
                           task.UserProfileId == null && unambiguousLegacyTodoEmails.Contains(task.AccountName))
            .ToListAsync(cancellationToken);
        var cachedTodoLists = await db.MicrosoftTodoLists
            .Where(list => list.UserProfileId == userProfileId ||
                           list.UserProfileId == null && unambiguousLegacyTodoEmails.Contains(list.AccountName))
            .ToListAsync(cancellationToken);
        db.MicrosoftTodoTasks.RemoveRange(cachedTodoTasks);
        db.MicrosoftTodoLists.RemoveRange(cachedTodoLists);

        var authStates = await db.AuthStates
            .Where(state => state.UserProfileId == userProfileId)
            .ToListAsync(cancellationToken);
        if (authStates.Count > 0)
        {
            db.AuthStates.RemoveRange(authStates);
        }

        var user = await db.UserProfiles.SingleOrDefaultAsync(user => user.Id == userProfileId, cancellationToken);
        if (user != null)
        {
            var tombstone = new DeletedUserProfileEntity
            {
                UserProfileId = userProfileId,
                DeletedAt = DateTimeOffset.UtcNow,
                Reason = "user_account_deletion",
                SoleMemberWorkspaceCount = counts.SoleMemberWorkspaceCount,
                SharedWorkspaceCount = counts.SharedWorkspaceCount,
                BoardCount = counts.BoardCount,
                TaskCount = counts.TaskCount,
                ListCount = counts.ListCount,
                BillingProvider = billing?.Provider ?? string.Empty,
                BillingSubscriptionStatus = ResolveTombstoneBillingSubscriptionStatus(billing, billingDeletionResult),
                WarningCount = warningCount
            };

            foreach (var code in NormalizeWarningCodes(warningCodes))
            {
                tombstone.Warnings.Add(new DeletedUserProfileWarningEntity
                {
                    Code = code,
                    CreatedAt = tombstone.DeletedAt
                });
            }

            db.DeletedUserProfiles.Add(tombstone);
            db.UserProfiles.Remove(user);
        }

        accountSecurityAuditWriter.Add(db, completedAuditEvent);
        await transactionalEmailOutbox.AddOnceAsync(db, completionEmail, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (ownership is not null && !await AccountDeletionLocalCompletion.AdvanceAsync(db,
            ownership.OperationId, userProfileId, ownership.AttemptToken, cancellationToken))
            throw new AccountDeletionOwnershipLostException();
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation(
            "Kanban account deletion removed data. SoleWorkspaces={SoleWorkspaceCount}; SharedMemberships={SharedWorkspaceCount}",
            counts.SoleMemberWorkspaceCount,
            counts.SharedWorkspaceCount);
    }

    private async Task QueueOwnedExportDeletionAsync(KanbanDbContext db, int userProfileId, CancellationToken cancellationToken)
    {
        // Serialize with export publication before reading blob identities. A worker
        // that loses this race can only leave its independently tracked attempt.
        var now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        await db.WorkspaceExportJobs.Where(job => job.RequestedByUserProfileId == userProfileId
                && (job.Status == "queued" || job.Status == "processing"))
            .ExecuteUpdateAsync(setters => setters.SetProperty(job => job.Status, "canceled")
                .SetProperty(job => job.LockedBy, string.Empty)
                .SetProperty(job => job.LockedUntil, (DateTimeOffset?)null)
                .SetProperty(job => job.UpdatedAt, now), cancellationToken);
        var blobNames = await db.WorkspaceExportJobs.AsNoTracking()
            .Where(job => job.RequestedByUserProfileId == userProfileId && job.BlobName != string.Empty)
            .Select(job => job.BlobName).Distinct().ToListAsync(cancellationToken);
        foreach (var blobName in blobNames)
            await blobDeletionQueue.EnqueueAsync(db, blobName, null, "account_deletion_export", cancellationToken);
    }

    private static string? GetManagementMode(BillingStatus? status)
    {
        if (status == null)
        {
            return null;
        }

        if (status.SubscriptionStatus == "disabled")
        {
            return "disabled";
        }

        if (string.Equals(status.Provider, "apple", StringComparison.OrdinalIgnoreCase))
        {
            return "app_store";
        }

        if (string.Equals(status.Provider, "google_play", StringComparison.OrdinalIgnoreCase))
        {
            return "play_store";
        }

        return string.IsNullOrWhiteSpace(status.Provider) ? "checkout" : "portal";
    }

    private static void AddWarning(
        ICollection<string> warnings,
        ICollection<string> warningCodes,
        string message,
        string code)
    {
        warnings.Add(message);
        warningCodes.Add(code);
    }

    private static string ResolveTombstoneBillingSubscriptionStatus(
        BillingStatus? billing,
        BillingAccountDeletionResultDto billingDeletionResult)
    {
        if (billing == null)
        {
            return string.Empty;
        }

        var canceledStatuses = billingDeletionResult.CanceledSubscriptions
            .Select(subscription => subscription.Status)
            .Where(status => !string.IsNullOrWhiteSpace(status))
            .Select(status => status.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(status => status, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (canceledStatuses.Count == 1)
        {
            return canceledStatuses[0];
        }

        if (canceledStatuses.Count > 1)
        {
            return "mixed";
        }

        return billingDeletionResult.Deleted ? "deleted" : billing.SubscriptionStatus ?? string.Empty;
    }

    private static IReadOnlyList<string> NormalizeWarningCodes(IEnumerable<string> warningCodes)
    {
        return warningCodes
            .Select(code => code.Trim())
            .Where(code => code.Length is > 0 and <= 120 && code.All(IsWarningCodeCharacter))
            .Distinct(StringComparer.Ordinal)
            .Take(20)
            .ToList();
    }

    private static bool IsWarningCodeCharacter(char value) =>
        value is >= 'a' and <= 'z' ||
        value is >= '0' and <= '9' ||
        value == '_';

    private static IReadOnlyList<string> BuildDeletedDataList(AccountDeletionCounts counts)
    {
        var items = new List<string>
        {
            "Kanban cloud sign-in sessions and login methods",
            "Microsoft To Do integration tokens and cached To Do rows",
            "Workspace memberships for shared cloud workspaces"
        };

        if (counts.SoleMemberWorkspaceCount > 0)
        {
            items.Add("Sole-member cloud workspaces, boards, lists, tasks, tags, steps, attachments, and task history");
        }

        return items;
    }

    private static IReadOnlyList<string> BuildRetainedDataList(BillingStatus? billing)
    {
        var items = new List<string>
        {
            "Minimal operational logs without task content"
        };

        if (billing != null)
        {
            items.Add("Billing ledger, provider events, invoices/payment attempts, and audit records required for tax, accounting, fraud, dispute, or support purposes; billing contact details are anonymized where possible");
        }

        return items;
    }

    private sealed record AccountDeletionCounts(
        int LinkedIdentityCount,
        int ConnectedMicrosoftTodoCount,
        int WorkspaceCount,
        int SoleMemberWorkspaceCount,
        int SharedWorkspaceCount,
        int BoardCount,
        int TaskCount,
        int ListCount);

    private static AccountSecurityAuditEvent CreateDeletionSecurityEvent(
        int userProfileId,
        string eventType,
        string result,
        string accountEmail,
        AccountSecurityRequestContext requestContext,
        string correlationId,
        IReadOnlyDictionary<string, string?> metadata) =>
        new(
            userProfileId,
            eventType,
            result,
            AccountDeletionProvider,
            accountEmail,
            true,
            null,
            DateTimeOffset.UtcNow,
            requestContext,
            correlationId,
            metadata);

    private static IReadOnlyDictionary<string, string?> BuildDeletionMetadata(
        string reason,
        AccountDeletionCounts counts,
        BillingStatus? billing,
        BillingAccountDeletionResultDto? billingResult,
        IReadOnlyCollection<string> warningCodes)
    {
        var metadata = new Dictionary<string, string?>
        {
            ["reason"] = reason,
            ["linkedIdentityCount"] = counts.LinkedIdentityCount.ToString(CultureInfo.InvariantCulture),
            ["connectedMicrosoftTodoCount"] = counts.ConnectedMicrosoftTodoCount.ToString(CultureInfo.InvariantCulture),
            ["workspaceCount"] = counts.WorkspaceCount.ToString(CultureInfo.InvariantCulture),
            ["soleMemberWorkspaceCount"] = counts.SoleMemberWorkspaceCount.ToString(CultureInfo.InvariantCulture),
            ["sharedWorkspaceCount"] = counts.SharedWorkspaceCount.ToString(CultureInfo.InvariantCulture),
            ["boardCount"] = counts.BoardCount.ToString(CultureInfo.InvariantCulture),
            ["taskCount"] = counts.TaskCount.ToString(CultureInfo.InvariantCulture),
            ["listCount"] = counts.ListCount.ToString(CultureInfo.InvariantCulture),
            ["billingProvider"] = billing?.Provider,
            ["billingSubscriptionStatus"] = billing?.SubscriptionStatus,
            ["billingDeleted"] = billingResult?.Deleted.ToString(CultureInfo.InvariantCulture),
            ["billingContactAnonymized"] = billingResult?.ContactAnonymized.ToString(CultureInfo.InvariantCulture)
        };

        var normalizedWarningCodes = NormalizeWarningCodes(warningCodes);
        if (normalizedWarningCodes.Count > 0)
        {
            metadata["warningCodes"] = string.Join(",", normalizedWarningCodes);
        }

        return metadata;
    }

    private async Task RecordFailedAuditBestEffortAsync(
        int userProfileId,
        string accountEmail,
        AccountSecurityRequestContext requestContext,
        string deletionCorrelationId,
        AccountDeletionCounts counts,
        BillingStatus? billing,
        string failureReason,
        CancellationToken cancellationToken)
    {
        try
        {
            await accountSecurityAuditWriter.RecordAsync(
                CreateDeletionSecurityEvent(
                    userProfileId,
                    AccountSecurityEventNames.AccountDeletionFailed,
                    AccountSecurityEventNames.ResultFailed,
                    accountEmail,
                    requestContext,
                    $"{deletionCorrelationId}:failed:{failureReason}",
                    BuildDeletionMetadata(
                        failureReason,
                        counts,
                        billing,
                        null,
                        [])),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                "Failed to record account deletion failure audit event. Reason={Reason}; ErrorType={ErrorType}",
                failureReason,
                ex.GetType().FullName);
        }
    }

    private async Task RecordAlreadyDeletedAuditBestEffortAsync(
        CurrentUser currentUser,
        int deletedUserProfileId,
        CancellationToken cancellationToken)
    {
        try
        {
            await accountSecurityAuditWriter.RecordAsync(
                CreateDeletionSecurityEvent(
                    deletedUserProfileId,
                    AccountSecurityEventNames.AccountDeletionAlreadyDeleted,
                    AccountSecurityEventNames.ResultSuccess,
                    currentUser.Email,
                    accountSecurityRequestContextAccessor.Capture(),
                    $"account_deletion_already_deleted:{deletedUserProfileId}:{DateTimeOffset.UtcNow.UtcTicks}",
                    new Dictionary<string, string?>
                    {
                        ["reason"] = "tombstone_exists"
                    }),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                "Failed to record already-deleted account audit event. ErrorType={ErrorType}",
                ex.GetType().FullName);
        }
    }
}
