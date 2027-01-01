using System.Data;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Email;
using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Notifications;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace KanbanTasker.Application.Workspaces;

public sealed class WorkspaceProvisioningService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    ICurrentUserAccessor currentUserAccessor,
    IUserActivityTracker userActivityTracker,
    ITransactionalEmailOutbox transactionalEmailOutbox,
    IBillingFeatureGate billingFeatureGate,
    IWorkspaceOwnerAuthorizationService ownerAuthorization,
    ITaskReminderJobService taskReminderJobService,
    ITaskReminderWakeupScheduler taskReminderWakeupScheduler,
    TimeProvider timeProvider) : IWorkspaceProvisioningService, IWorkspaceBootstrapService
{
    public async Task<WorkspaceDto> EnsureDefaultWorkspaceAsync(CancellationToken cancellationToken = default)
    {
        var userProfileId = await GetOrProvisionUserProfileIdAsync(cancellationToken);
        await billingFeatureGate.EnsureWorkspaceAccessAllowedAsync(userProfileId.ToString(), cancellationToken);
        var currentUser = currentUserAccessor.GetCurrentUser() with { UserProfileId = userProfileId };
        WorkspaceSession? existing;
        await using (var db = await dbContextFactory.CreateDbContextAsync(cancellationToken))
        await using (var transaction = await BeginProfileProvisioningAsync(db, currentUser, cancellationToken))
        {
            existing = await GetFirstWorkspaceSessionAsync(db, userProfileId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        if (existing != null)
            return await GetWorkspaceDetailsAsync(existing.WorkspaceId, cancellationToken);

        var admission = await ReadCreationAdmissionAsync(userProfileId, cancellationToken);
        var session = await ProvisionDefaultWorkspaceAsync(currentUser, cancellationToken, admission);
        return await GetWorkspaceDetailsAsync(session.WorkspaceId, cancellationToken);
    }

    public async Task<WorkspaceSession> GetOrCreateDefaultWorkspaceAsync(CancellationToken cancellationToken = default)
    {
        var currentUser = currentUserAccessor.GetCurrentUser();
        var existingUserProfileId = await TryGetExistingUserProfileIdAsync(currentUser, cancellationToken);
        if (existingUserProfileId is { } userProfileId)
        {
            var existingSession = await GetFirstWorkspaceSessionAsync(userProfileId, cancellationToken);
            if (existingSession != null)
            {
                await userActivityTracker.RecordSeenAsync(userProfileId, cancellationToken);
                return existingSession;
            }
        }

        var session = await ProvisionDefaultWorkspaceAsync(currentUser, cancellationToken);
        await userActivityTracker.RecordSeenAsync(session.UserProfileId, cancellationToken);
        return session;
    }

    public async Task<WorkspaceSession> GetDefaultWorkspaceAsync(CancellationToken cancellationToken = default)
    {
        var currentUser = currentUserAccessor.GetCurrentUser();
        var userProfileId = await TryGetExistingUserProfileIdAsync(currentUser, cancellationToken);
        if (userProfileId == null)
        {
            throw new WorkspaceException(WorkspaceException.NotFound, "Workspace not found.");
        }

        var session = await GetFirstWorkspaceSessionAsync(userProfileId.Value, cancellationToken);
        if (session == null)
        {
            throw new WorkspaceException(WorkspaceException.NotFound, "Workspace not found.");
        }

        await userActivityTracker.RecordSeenAsync(userProfileId.Value, cancellationToken);
        return session;
    }

    public async Task<WorkspaceSession> GetWorkspaceAsync(int workspaceId, CancellationToken cancellationToken = default)
    {
        var currentUser = currentUserAccessor.GetCurrentUser();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var profiles = db.UserProfiles.AsNoTracking();
        profiles = currentUser.UserProfileId is { } profileId
            ? profiles.Where(profile => profile.Id == profileId)
            : profiles.Where(profile => profile.Provider == currentUser.Provider && profile.SubjectId == currentUser.SubjectId);
        var resolved = await (from profile in profiles
                              from member in db.WorkspaceMembers.AsNoTracking()
                                  .Where(member => member.UserProfileId == profile.Id &&
                                                   member.WorkspaceId == workspaceId &&
                                                   member.Workspace != null && member.Workspace.ArchivedAt == null)
                                  .DefaultIfEmpty()
                              select new
                              {
                                  UserProfileId = profile.Id,
                                  WorkspaceId = (int?)member.WorkspaceId,
                                  WorkspaceName = member.Workspace!.Name
                              }).SingleOrDefaultAsync(cancellationToken);
        if (resolved == null && currentUser.UserProfileId.HasValue)
        {
            throw new WorkspaceException(WorkspaceException.UserProfileNotFound, "The authenticated Kanban user profile no longer exists.");
        }
        if (resolved?.WorkspaceId == null)
        {
            throw new WorkspaceException(WorkspaceException.NotFound, "Workspace not found.");
        }

        await userActivityTracker.RecordSeenAsync(resolved.UserProfileId, cancellationToken);
        return new WorkspaceSession(resolved.UserProfileId, resolved.WorkspaceId.Value, resolved.WorkspaceName);
    }

    public async Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(CancellationToken cancellationToken = default)
        => await GetWorkspacesAsync(includeArchived: false, cancellationToken);

    public async Task<WorkspaceDto> GetWorkspaceDetailsAsync(
        int workspaceId,
        CancellationToken cancellationToken = default)
    {
        var currentUser = currentUserAccessor.GetCurrentUser();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var resolved = await WorkspaceReadQueries.ResolveActiveWorkspaceDetails(db,
                currentUser.UserProfileId, currentUser.Provider, currentUser.SubjectId, workspaceId)
            .SingleOrDefaultAsync(cancellationToken);
        if (resolved is null && currentUser.UserProfileId.HasValue)
        {
            throw new WorkspaceException(WorkspaceException.UserProfileNotFound, "The authenticated Kanban user profile no longer exists.");
        }

        if (resolved?.Workspace is not { } workspace)
        {
            throw new WorkspaceException(WorkspaceException.NotFound, "Workspace not found.");
        }

        await userActivityTracker.RecordSeenAsync(resolved.UserProfileId, cancellationToken);
        return workspace;
    }

    public async Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(
        bool includeArchived,
        CancellationToken cancellationToken = default)
    {
        var currentUser = currentUserAccessor.GetCurrentUser();
        var userProfileId = await TryGetExistingUserProfileIdAsync(currentUser, cancellationToken);
        if (userProfileId == null)
        {
            return [];
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = db.WorkspaceMembers.AsNoTracking()
            .Where(member => member.UserProfileId == userProfileId &&
                             member.Workspace != null);
        if (!includeArchived)
        {
            query = query.Where(member => member.Workspace!.ArchivedAt == null);
        }

        var workspaces = await query
            .OrderBy(member => member.Workspace!.Name)
            .Select(member => new WorkspaceDto
            {
                Id = member.WorkspaceId,
                Name = member.Workspace!.Name,
                Description = member.Workspace.Description,
                Slug = member.Workspace.Slug,
                Role = member.Role,
                CreatedAt = member.Workspace.CreatedAt,
                ArchivedAt = member.Workspace.ArchivedAt,
                BoardCount = db.Boards.Count(board => board.WorkspaceId == member.WorkspaceId),
                ListCount = db.Lists.Count(list => list.WorkspaceId == member.WorkspaceId && list.ArchivedAt == null)
            })
            .ToListAsync(cancellationToken);

        await userActivityTracker.RecordSeenAsync(userProfileId.Value, cancellationToken);
        return workspaces;
    }

    public async Task<WorkspaceDto> CreateWorkspaceAsync(WorkspaceDto workspace, CancellationToken cancellationToken = default)
    {
        var userProfileId = await GetOrProvisionUserProfileIdWithoutActivityAsync(cancellationToken);
        var name = NormalizeName(workspace.Name);
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new WorkspaceException(WorkspaceException.NameRequired, "Workspace name is required.");
        }

        WorkspaceEntity entity;
        try
        {
            var admission = await ReadCreationAdmissionAsync(userProfileId, cancellationToken);
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await ProfileMutationLock.BeginAsync(db, userProfileId, cancellationToken);
            await Account.AccountDeletionMutationAdmission.RequireActiveActorAsync(db, userProfileId, cancellationToken);
            await admission.EnsureAllowedAsync(db, userProfileId, cancellationToken);

            entity = new WorkspaceEntity
            {
                Name = name,
                Description = NormalizeDescription(workspace.Description),
                Slug = CreateSlug(name)
            };
            db.Workspaces.Add(entity);
            db.WorkspaceMembers.Add(new WorkspaceMemberEntity
            {
                Workspace = entity,
                UserProfileId = userProfileId,
                Role = "Owner"
            });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (BillingFeatureDeniedException)
        {
            await userActivityTracker.RecordSeenAsync(userProfileId, cancellationToken);
            throw;
        }

        await userActivityTracker.RecordSeenAsync(userProfileId, cancellationToken);

        return ToDto(entity, "Owner", 0, 0);
    }


    public async Task<WorkspaceDto> UpdateWorkspaceAsync(int workspaceId, UpdateWorkspaceRequestDto workspace, CancellationToken cancellationToken = default)
    {
        var name = NormalizeName(workspace.Name);
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new WorkspaceException(WorkspaceException.NameRequired, "Workspace name is required.");
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await ownerAuthorization.AuthorizeAsync(db, workspaceId, includeArchived: false, cancellationToken);
        var entity = await db.Workspaces.SingleAsync(item => item.Id == workspaceId, cancellationToken);
        entity.Name = name;
        entity.Description = NormalizeDescription(workspace.Description);
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(
            entity,
            "Owner",
            await db.Boards.CountAsync(board => board.WorkspaceId == entity.Id, cancellationToken),
            await db.Lists.CountAsync(list => list.WorkspaceId == entity.Id && list.ArchivedAt == null, cancellationToken));
    }

    public async Task ArchiveWorkspaceAsync(int workspaceId, CancellationToken cancellationToken = default)
    {
        // Different workspaces can share an account revision. PostgreSQL aborts one
        // writer on conflict. Recheck ownership and every member in a fresh snapshot.
        const int maxAttempts = 3;
        int affectedReminders;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                affectedReminders = await ArchiveInTransactionAsync(workspaceId, cancellationToken);
                break;
            }
            catch (Exception ex) when (attempt < maxAttempts && !cancellationToken.IsCancellationRequested &&
                                       IsAbortedArchive(ex))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(25 * attempt), cancellationToken);
            }
        }
        TaskReminderJobService.RecordCommittedArchive(affectedReminders);
        taskReminderWakeupScheduler.RequestRefresh();
    }

    private static bool IsAbortedArchive(Exception error)
    {
        // EF wraps provider exceptions. Never replay an uncertain commit after a connection failure.
        while ((error is DbUpdateException or InvalidOperationException) && error.InnerException is { } inner)
            error = inner;
        return error is PostgresException
        {
            SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected
        };
    }

    private async Task<int> ArchiveInTransactionAsync(int workspaceId, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await ownerAuthorization.AuthorizeAsync(db, workspaceId, includeArchived: false, cancellationToken);
        var workspace = await db.Workspaces.SingleOrDefaultAsync(item => item.Id == workspaceId, cancellationToken);
        if (workspace is null || workspace.ArchivedAt is not null)
        {
            throw new WorkspaceException(WorkspaceException.NotFound, "Workspace not found.");
        }

        var memberIds = await db.WorkspaceMembers.AsNoTracking()
            .Where(member => member.WorkspaceId == workspaceId)
            .Select(member => member.UserProfileId)
            .ToListAsync(cancellationToken);
        var membersWithoutAnotherWorkspace = await db.WorkspaceMembers.AsNoTracking()
            .Where(member => memberIds.Contains(member.UserProfileId) &&
                             member.WorkspaceId != workspaceId &&
                             member.Workspace != null &&
                             member.Workspace.ArchivedAt == null)
            .Select(member => member.UserProfileId)
            .Distinct()
            .ToListAsync(cancellationToken);
        if (memberIds.Any(memberId => !membersWithoutAnotherWorkspace.Contains(memberId)))
        {
            throw new WorkspaceException(WorkspaceException.LastWorkspace, "Every workspace member must retain at least one active workspace.");
        }

        workspace.ArchivedAt = timeProvider.GetUtcNow();
        var affectedReminders = await taskReminderJobService.SuspendForWorkspaceAsync(db, workspaceId, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return affectedReminders;
    }

    public async Task<WorkspaceDto> RestoreWorkspaceAsync(int workspaceId, CancellationToken cancellationToken = default)
    {
        var currentUser = currentUserAccessor.GetCurrentUser();
        var userProfileId = await TryGetExistingUserProfileIdAsync(currentUser, cancellationToken);
        if (userProfileId == null)
        {
            throw new WorkspaceException(WorkspaceException.NotFound, "Workspace not found.");
        }

        await using var authorizationDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await ownerAuthorization.AuthorizeAsync(authorizationDb, workspaceId, includeArchived: true, cancellationToken);
        var membership = await authorizationDb.WorkspaceMembers
            .Include(member => member.Workspace)
            .SingleOrDefaultAsync(
                member => member.UserProfileId == userProfileId && member.WorkspaceId == workspaceId,
                cancellationToken);
        if (membership?.Workspace is null)
        {
            throw new WorkspaceException(WorkspaceException.NotFound, "Workspace not found.");
        }

        if (membership.Workspace.ArchivedAt is not null)
        {
            var memberIds = await authorizationDb.WorkspaceMembers.AsNoTracking()
                .Where(member => member.WorkspaceId == workspaceId)
                .Select(member => member.UserProfileId)
                .ToListAsync(cancellationToken);
            if (!memberIds.Contains(userProfileId.Value))
            {
                throw new WorkspaceException(WorkspaceException.RestoreStateChanged, "Workspace membership changed. Retry the restore.");
            }
            var preflightActiveCounts = new Dictionary<int, int>();
            foreach (var memberId in memberIds)
            {
                var activeCount = await PlanUsageQueries.ActiveWorkspaces(authorizationDb, memberId)
                    .CountAsync(cancellationToken);
                preflightActiveCounts[memberId] = activeCount;
                await billingFeatureGate.EnsureWorkspaceCreationAllowedAsync(memberId.ToString(), activeCount, cancellationToken);
            }

            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            // Lock every affected account in a stable order before reading usage again.
            var orderedMemberIds = memberIds.Order().ToArray();
            await using var transaction = await ProfileMutationLock.BeginAsync(db, orderedMemberIds[0], cancellationToken);
            foreach (var memberId in orderedMemberIds.Skip(1))
            {
                if (!await ProfileMutationLock.AcquireAsync(db, memberId, cancellationToken))
                    throw new WorkspaceException(WorkspaceException.RestoreStateChanged, "Workspace membership changed. Retry the restore.");
            }
            await ownerAuthorization.AuthorizeAsync(db, workspaceId, includeArchived: true, cancellationToken);
            membership = await db.WorkspaceMembers
                .Include(member => member.Workspace)
                .SingleOrDefaultAsync(
                    member => member.UserProfileId == userProfileId && member.WorkspaceId == workspaceId,
                    cancellationToken);
            if (membership?.Workspace is null)
            {
                throw new WorkspaceException(WorkspaceException.NotFound, "Workspace not found.");
            }

            if (membership.Workspace.ArchivedAt is not null)
            {
                if (membership.Workspace.DeletionToken is not null)
                {
                    throw new WorkspaceException(WorkspaceException.DeletionInProgress, "Workspace deletion is in progress.");
                }

                var transactionMemberIds = await db.WorkspaceMembers.AsNoTracking()
                    .Where(member => member.WorkspaceId == workspaceId)
                    .Select(member => member.UserProfileId)
                    .ToListAsync(cancellationToken);
                if (!transactionMemberIds.Order().SequenceEqual(memberIds.Order()))
                {
                    throw new WorkspaceException(WorkspaceException.RestoreStateChanged, "Workspace membership changed. Retry the restore.");
                }

                foreach (var memberId in transactionMemberIds)
                {
                    var transactionActiveCount = await PlanUsageQueries.ActiveWorkspaces(db, memberId)
                        .CountAsync(cancellationToken);
                    if (!preflightActiveCounts.TryGetValue(memberId, out var preflightCount) ||
                        transactionActiveCount != preflightCount)
                    {
                        throw new WorkspaceException(
                            WorkspaceException.RestoreStateChanged,
                            "Workspace access changed while the restore was being prepared. Retry the restore.");
                    }
                    await billingFeatureGate.EnsureWorkspaceCreationAllowedAsync(memberId.ToString(), transactionActiveCount, cancellationToken);
                    await EnsureRestoredContentAllowedAsync(db, workspaceId, memberId, cancellationToken);
                }

                await RestoredTaskQueries.NormalizeAsync(RestoredTaskQueries.ForWorkspace(db, workspaceId), cancellationToken);
                membership.Workspace.ArchivedAt = null;
                await taskReminderJobService.ResumeForWorkspaceAsync(db, workspaceId, cancellationToken);
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            var boardCount = await db.Boards.CountAsync(board => board.WorkspaceId == workspaceId, cancellationToken);
            var listCount = await db.Lists.CountAsync(list => list.WorkspaceId == workspaceId && list.ArchivedAt == null, cancellationToken);
            taskReminderWakeupScheduler.RequestRefresh();
            await userActivityTracker.RecordSeenAsync(userProfileId.Value, cancellationToken);
            return ToDto(membership.Workspace, membership.Role, boardCount, listCount);
        }

        taskReminderWakeupScheduler.RequestRefresh();

        await userActivityTracker.RecordSeenAsync(userProfileId.Value, cancellationToken);
        return ToDto(
            membership.Workspace,
            membership.Role,
            await authorizationDb.Boards.CountAsync(board => board.WorkspaceId == workspaceId, cancellationToken),
            await authorizationDb.Lists.CountAsync(list => list.WorkspaceId == workspaceId && list.ArchivedAt == null, cancellationToken));
    }

    private async Task EnsureRestoredContentAllowedAsync(KanbanDbContext db, int workspaceId, int profileId, CancellationToken cancellationToken)
    {
        var boards = db.Boards.Where(board => board.WorkspaceId == workspaceId && board.ArchivedAt == null);
        var lists = db.Lists.Where(list => list.WorkspaceId == workspaceId && list.ArchivedAt == null);
        var boardCount = await boards.CountAsync(cancellationToken);
        var taskCount = await RestoredTaskQueries.ForWorkspace(db, workspaceId).CountAsync(cancellationToken);
        var listCount = await lists.CountAsync(cancellationToken);
        var itemCount = await (from item in db.ListItems
                               join list in lists on item.ListId equals list.Id
                               where item.ArchivedAt == null
                               select item.Id).CountAsync(cancellationToken);
        var accountId = profileId.ToString();
        if (boardCount > 0)
            await billingFeatureGate.EnsureBoardCreationAllowedAsync(accountId, checked(await PlanUsageQueries.ActiveBoards(db, profileId).CountAsync(cancellationToken) + boardCount - 1), cancellationToken);
        if (taskCount > 0)
            await billingFeatureGate.EnsureTaskCreationAllowedAsync(accountId, checked(await PlanUsageQueries.ActiveTasks(db, profileId).CountAsync(cancellationToken) + taskCount - 1), cancellationToken);
        if (listCount > 0)
            await billingFeatureGate.EnsureListCreationAllowedAsync(accountId, checked(await PlanUsageQueries.ActiveLists(db, profileId).CountAsync(cancellationToken) + listCount - 1), cancellationToken);
        if (itemCount > 0)
            await billingFeatureGate.EnsureListItemCreationAllowedAsync(accountId, checked(await PlanUsageQueries.ActiveListItems(db, profileId).CountAsync(cancellationToken) + itemCount - 1), cancellationToken);
    }

    public async Task<int> GetOrProvisionUserProfileIdAsync(CancellationToken cancellationToken = default)
    {
        var userProfileId = await GetOrProvisionUserProfileIdWithoutActivityAsync(cancellationToken);
        await userActivityTracker.RecordSeenAsync(userProfileId, cancellationToken);
        return userProfileId;
    }

    private async Task<int> GetOrProvisionUserProfileIdWithoutActivityAsync(CancellationToken cancellationToken)
    {
        var currentUser = currentUserAccessor.GetCurrentUser();
        var existingUserProfileId = await TryGetExistingUserProfileIdAsync(currentUser, cancellationToken);
        if (existingUserProfileId is { } userProfileId)
        {
            return userProfileId;
        }

        var user = await ProvisionUserProfileAsync(currentUser, cancellationToken);
        return user.Id;
    }

    private async Task<int?> TryGetExistingUserProfileIdAsync(CurrentUser currentUser, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        if (currentUser.UserProfileId is { } userProfileId)
        {
            var exists = await db.UserProfiles.AsNoTracking()
                .AnyAsync(user => user.Id == userProfileId, cancellationToken);
            if (!exists)
            {
                throw new WorkspaceException(WorkspaceException.UserProfileNotFound, "The authenticated Kanban user profile no longer exists.");
            }

            return userProfileId;
        }

        return await db.UserProfiles.AsNoTracking()
            .Where(user => user.Provider == currentUser.Provider && user.SubjectId == currentUser.SubjectId)
            .Select(user => (int?)user.Id)
            .SingleOrDefaultAsync(cancellationToken);
    }

    private async Task<WorkspaceSession?> GetFirstWorkspaceSessionAsync(
        int userProfileId,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await GetFirstWorkspaceSessionAsync(db, userProfileId, cancellationToken);
    }

    private static async Task<WorkspaceSession?> GetFirstWorkspaceSessionAsync(
        KanbanDbContext db, int userProfileId, CancellationToken cancellationToken)
    {
        var membership = await db.WorkspaceMembers.AsNoTracking()
            .Where(member => member.UserProfileId == userProfileId &&
                             member.Workspace != null &&
                             member.Workspace.ArchivedAt == null)
            .OrderBy(member => member.WorkspaceId)
            .Select(member => new
            {
                member.UserProfileId,
                member.WorkspaceId,
                WorkspaceName = member.Workspace!.Name
            })
            .FirstOrDefaultAsync(cancellationToken);

        return membership == null
            ? null
            : new WorkspaceSession(membership.UserProfileId, membership.WorkspaceId, membership.WorkspaceName);
    }

    private async Task<WorkspaceSession> ProvisionDefaultWorkspaceAsync(
        CurrentUser currentUser,
        CancellationToken cancellationToken,
        WorkspaceCreationAdmission? admission = null)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var provisioning = await BeginProfileProvisioningAsync(db, currentUser, cancellationToken);
        var user = provisioning.User;
        var existingSession = await GetFirstWorkspaceSessionAsync(db, user.Id, cancellationToken);
        if (existingSession != null)
        {
            await provisioning.CommitAsync(cancellationToken);
            return existingSession;
        }

        if (admission != null)
            await admission.EnsureAllowedAsync(db, user.Id, cancellationToken);

        var workspace = new WorkspaceEntity
        {
            Name = "Default Workspace",
            Slug = $"workspace-{user.Id}-{Guid.NewGuid():N}"
        };
        db.Workspaces.Add(workspace);
        db.WorkspaceMembers.Add(new WorkspaceMemberEntity
        {
            Workspace = workspace,
            UserProfileId = user.Id,
            Role = "Owner"
        });
        if (provisioning.Created)
        {
            await AddAccountCreatedEmailAsync(db, user, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        await provisioning.CommitAsync(cancellationToken);

        return new WorkspaceSession(user.Id, workspace.Id, workspace.Name);
    }

    private async Task<WorkspaceCreationAdmission> ReadCreationAdmissionAsync(int profileId, CancellationToken cancellationToken)
    {
        Guid generation;
        await using (var db = await dbContextFactory.CreateDbContextAsync(cancellationToken))
        {
            generation = await WorkspaceCreationAdmission.ReadGenerationAsync(db, profileId, cancellationToken);
        }

        // A forced entitlement refresh can acquire this same profile lock on another connection.
        var policy = await billingFeatureGate.GetWorkspaceCreationPolicyAsync(profileId.ToString(), cancellationToken);
        return new WorkspaceCreationAdmission(policy, generation);
    }

    private async Task<UserProfileEntity> ProvisionUserProfileAsync(
        CurrentUser currentUser,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var provisioning = await BeginProfileProvisioningAsync(db, currentUser, cancellationToken);
        if (provisioning.Created)
        {
            await AddAccountCreatedEmailAsync(db, provisioning.User, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }

        await provisioning.CommitAsync(cancellationToken);
        return provisioning.User;
    }

    private static async Task<UserProfileProvisioningTransaction> BeginProfileProvisioningAsync(
        KanbanDbContext db,
        CurrentUser currentUser,
        CancellationToken cancellationToken)
    {
        var candidate = new UserProfileEntity
        {
            Provider = currentUser.Provider,
            SubjectId = currentUser.SubjectId,
            DisplayName = currentUser.DisplayName,
            Email = currentUser.Email
        };
        return await UserProfileProvisioningTransaction.BeginAsync(db, currentUser.UserProfileId, candidate, cancellationToken)
            ?? throw new WorkspaceException(WorkspaceException.UserProfileNotFound, "The authenticated Kanban user profile no longer exists.");
    }

    private Task<bool> AddAccountCreatedEmailAsync(
        KanbanDbContext db,
        UserProfileEntity user,
        CancellationToken cancellationToken) =>
        transactionalEmailOutbox.AddOnceAsync(
            db,
            new TransactionalEmailRequest(
                TransactionalEmailTemplate.AccountCreated,
                user.Email,
                user.DisplayName,
                user.Id,
                $"account_created:{user.Id}"),
            cancellationToken);

    private static WorkspaceDto ToDto(WorkspaceEntity workspace, string role, int boardCount, int listCount) => new()
    {
        Id = workspace.Id,
        Name = workspace.Name,
        Description = workspace.Description,
        Slug = workspace.Slug,
        Role = role,
        CreatedAt = workspace.CreatedAt,
        ArchivedAt = workspace.ArchivedAt,
        BoardCount = boardCount,
        ListCount = listCount
    };

    private static string NormalizeName(string? name)
    {
        var normalized = name?.Trim() ?? string.Empty;
        return normalized.Length > 160 ? normalized[..160] : normalized;
    }

    private static string NormalizeDescription(string? description)
    {
        var normalized = description?.Trim() ?? string.Empty;
        return normalized.Length > 500 ? normalized[..500] : normalized;
    }

    private static string CreateSlug(string name)
    {
        var slug = new string(name.ToLowerInvariant().Select(character => char.IsLetterOrDigit(character) ? character : '-').ToArray());
        slug = string.Join('-', slug.Split('-', StringSplitOptions.RemoveEmptyEntries));
        return $"{(string.IsNullOrWhiteSpace(slug) ? "workspace" : slug)}-{Guid.NewGuid():N}";
    }
}
