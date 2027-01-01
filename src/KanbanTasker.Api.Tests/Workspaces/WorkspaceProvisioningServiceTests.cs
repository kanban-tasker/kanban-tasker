using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Email;
using KanbanTasker.Application.Notifications;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;

namespace KanbanTasker.Api.Tests;

public sealed partial class WorkspaceProvisioningServiceTests
{
    public class GateProxy : System.Reflection.DispatchProxy
    {
        public Func<System.Reflection.MethodInfo, object?[]?, object?> Handler { get; set; } = null!;
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
            => Handler(targetMethod ?? throw new InvalidOperationException(), args);
    }

    [Fact]
    public async Task CreateWorkspaceAsync_RejectsDeletingActorBeforeQuotaOrInsert()
    {
        using var factory = new TestDbFactory();
        var (_, profileId) = await SeedWorkspaceAsync(factory, DateTimeOffset.UtcNow);
        await using var db = factory.CreateDbContext();
        await db.UserProfiles.ExecuteUpdateAsync(setters => setters.SetProperty(profile => profile.DeletionRequestedAt, DateTimeOffset.UtcNow));
        var previous = await db.Workspaces.CountAsync();
        var service = CreateService(factory,
            new CurrentUser("kanban", "profile:1", "Test", "test@example.com", profileId), new RecordingUserActivityTracker());
        await Assert.ThrowsAsync<KanbanTasker.Application.Account.AccountDeletionPendingException>(() =>
            service.CreateWorkspaceAsync(new() { Name = "Rejected" }));
        Assert.Equal(previous, await db.Workspaces.CountAsync());
    }

    [Fact]
    public async Task RestoreRejectsMembershipRemovedBeforeMemberSnapshot()
    {
        using var factory = new TestDbFactory();
        var (workspaceId, profileId) = await SeedWorkspaceAsync(factory, DateTimeOffset.UtcNow);
        await using var seed = factory.CreateDbContext();
        (await seed.Workspaces.FindAsync(workspaceId))!.ArchivedAt = DateTimeOffset.UtcNow;
        await seed.SaveChangesAsync();
        var interceptor = new RemoveMembershipBeforeSnapshot(workspaceId);
        var intercepted = new InterceptedDbFactory(new DbContextOptionsBuilder<KanbanDbContext>()
            .UseSqlite(seed.Database.GetConnectionString())
            .AddInterceptors(interceptor).Options);
        var service = CreateService(intercepted,
            new CurrentUser("kanban", "profile:1", "Test", "test@example.com", profileId),
            new RecordingUserActivityTracker());

        var error = await Assert.ThrowsAsync<WorkspaceException>(() => service.RestoreWorkspaceAsync(workspaceId));

        Assert.True(interceptor.Removed);
        Assert.Equal(WorkspaceException.RestoreStateChanged, error.Code);
        await using var verify = factory.CreateDbContext();
        Assert.NotNull((await verify.Workspaces.FindAsync(workspaceId))!.ArchivedAt);
        Assert.Empty(await verify.WorkspaceMembers.ToListAsync());
    }

    private sealed class InterceptedDbFactory(DbContextOptions<KanbanDbContext> options) : IDbContextFactory<KanbanDbContext>
    {
        public KanbanDbContext CreateDbContext() => new(options);
    }

    private sealed class RemoveMembershipBeforeSnapshot(int workspaceId) : DbCommandInterceptor
    {
        public bool Removed { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (!Removed && command.CommandText.ReplaceLineEndings("\n").StartsWith("SELECT \"w\".\"UserProfileId\"\nFROM \"WorkspaceMembers\"", StringComparison.Ordinal))
            {
                Removed = true;
                await using var delete = command.Connection!.CreateCommand();
                delete.CommandText = "DELETE FROM \"WorkspaceMembers\" WHERE \"WorkspaceId\" = @workspaceId";
                var parameter = delete.CreateParameter();
                parameter.ParameterName = "@workspaceId";
                parameter.Value = workspaceId;
                delete.Parameters.Add(parameter);
                await delete.ExecuteNonQueryAsync(cancellationToken);
            }
            return result;
        }
    }

    [Theory]
    [InlineData("max_boards", 4)]
    [InlineData("max_tasks", 76)]
    [InlineData("max_lists", 4)]
    [InlineData("max_list_items", 31)]
    public async Task RestoreRejectsOverLimitArchivedGraph(string feature, int count)
    {
        using var factory = new TestDbFactory();
        var (workspace, profile) = await SeedWorkspaceAsync(factory, DateTimeOffset.UtcNow);
        await using (var db = factory.CreateDbContext())
        {
            (await db.Workspaces.FindAsync(workspace))!.ArchivedAt = DateTimeOffset.UtcNow;
            var board = new BoardEntity { WorkspaceId = workspace, Name = "Preserved" };
            db.Boards.Add(board);
            var list = new TaskListEntity { WorkspaceId = workspace, Name = "Preserved", NormalizedName = "PRESERVED" };
            db.Lists.Add(list);
            for (var index = 0; index < count; index++)
            {
                if (feature == "max_boards" && index > 0) db.Boards.Add(new() { WorkspaceId = workspace, Name = $"Board {index}" });
                if (feature == "max_tasks") db.Tasks.Add(new() { Board = board, Title = $"Task {index}", Category = "Backlog" });
                if (feature == "max_lists" && index > 0) db.Lists.Add(new() { WorkspaceId = workspace, Name = $"List {index}", NormalizedName = $"LIST {index}" });
                if (feature == "max_list_items") db.ListItems.Add(new() { List = list, Title = $"Item {index}" });
            }
            await db.SaveChangesAsync();
        }
        var checkedFeature = false;
        var gate = RestoreGate((method, args) =>
        {
            var target = feature switch { "max_boards" => "EnsureBoardCreationAllowedAsync", "max_tasks" => "EnsureTaskCreationAllowedAsync", "max_lists" => "EnsureListCreationAllowedAsync", _ => "EnsureListItemCreationAllowedAsync" };
            if (method != target) return Task.CompletedTask;
            checkedFeature = true;
            Assert.Equal(count - 1, (int)args![1]!);
            return Task.FromException(new BillingFeatureDeniedException(feature, "Disposable quota denial", "free"));
        });
        var service = CreateService(factory, new CurrentUser("kanban", "profile:1", "Test", "test@example.com", profile), new RecordingUserActivityTracker(), billing: gate);
        await Assert.ThrowsAsync<BillingFeatureDeniedException>(() => service.RestoreWorkspaceAsync(workspace));
        Assert.True(checkedFeature);
        await using var verify = factory.CreateDbContext();
        Assert.NotNull((await verify.Workspaces.FindAsync(workspace))!.ArchivedAt);
    }

    [Theory]
    [InlineData(75)]
    [InlineData(76)]
    public async Task WorkspaceRestore_CountsLegacyActiveDescendants_AndNormalizesOnlyOnSuccess(int count)
    {
        using var factory = new TestDbFactory();
        var (workspace, profile) = await SeedWorkspaceAsync(factory, DateTimeOffset.UtcNow);
        await using (var db = factory.CreateDbContext())
        {
            (await db.Workspaces.FindAsync(workspace))!.ArchivedAt = DateTimeOffset.UtcNow;
            var board = new BoardEntity { WorkspaceId = workspace, Name = "Active board" };
            var archivedBoard = new BoardEntity { WorkspaceId = workspace, Name = "Archived board", ArchivedAt = DateTimeOffset.UtcNow };
            db.Boards.AddRange(board, archivedBoard);
            db.Tasks.AddRange(Enumerable.Range(0, count).Select(index => new TaskEntity
                { Board = board, Title = $"Legacy {index}", Category = "Backlog", ArchivedAt = DateTimeOffset.UtcNow }));
            db.Tasks.Add(new() { Board = board, Title = "Individually archived", Category = "Backlog", IsArchived = true, ArchivedAt = DateTimeOffset.UtcNow });
            db.Tasks.Add(new() { Board = archivedBoard, Title = "Archived parent", Category = "Backlog", ArchivedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }
        var checkedTasks = false;
        var gate = RestoreGate((method, args) =>
        {
            if (method != nameof(IBillingFeatureGate.EnsureTaskCreationAllowedAsync)) return Task.CompletedTask;
            checkedTasks = true;
            Assert.Equal(count - 1, (int)args![1]!);
            return count > 75 ? Task.FromException(new BillingFeatureDeniedException("max_tasks", "Disposable denial", "free")) : Task.CompletedTask;
        });
        var service = CreateService(factory, new CurrentUser("kanban", "profile:1", "Test", "test@example.com", profile), new RecordingUserActivityTracker(), billing: gate);
        if (count > 75) await Assert.ThrowsAsync<BillingFeatureDeniedException>(() => service.RestoreWorkspaceAsync(workspace));
        else await service.RestoreWorkspaceAsync(workspace);
        Assert.True(checkedTasks);
        await using var verify = factory.CreateDbContext();
        Assert.Equal(count > 75, (await verify.Workspaces.FindAsync(workspace))!.ArchivedAt is not null);
        Assert.Equal(count > 75 ? count + 2 : 2, await verify.Tasks.CountAsync(task => task.ArchivedAt != null));
    }

    [Fact]
    public async Task RestoreRevalidatesWorkspacePolicyAfterLock()
    {
        using var factory = new TestDbFactory();
        var (workspace, profile) = await SeedWorkspaceAsync(factory, DateTimeOffset.UtcNow);
        await using (var db = factory.CreateDbContext())
        {
            (await db.Workspaces.FindAsync(workspace))!.ArchivedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }
        var checks = 0;
        var gate = RestoreGate((method, _) => method == nameof(IBillingFeatureGate.EnsureWorkspaceCreationAllowedAsync) && ++checks == 2
            ? Task.FromException(new BillingFeatureDeniedException("max_workspaces", "Policy changed", "free")) : Task.CompletedTask);
        var service = CreateService(factory, new CurrentUser("kanban", "profile:1", "Test", "test@example.com", profile), new RecordingUserActivityTracker(), billing: gate);
        await Assert.ThrowsAsync<BillingFeatureDeniedException>(() => service.RestoreWorkspaceAsync(workspace));
        Assert.Equal(2, checks);
        await using var verify = factory.CreateDbContext();
        Assert.NotNull((await verify.Workspaces.FindAsync(workspace))!.ArchivedAt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoreRejectsUsageOrMembershipDriftBeforeLock(bool membershipDrift)
    {
        using var factory = new TestDbFactory();
        var (workspace, profile) = await SeedWorkspaceAsync(factory, DateTimeOffset.UtcNow);
        await using (var db = factory.CreateDbContext())
        {
            (await db.Workspaces.FindAsync(workspace))!.ArchivedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }
        var changed = false;
        var gate = RestoreGate(async (method, _) =>
        {
            if (method != nameof(IBillingFeatureGate.EnsureWorkspaceCreationAllowedAsync) || changed) return;
            changed = true;
            if (!membershipDrift) await SeedAdditionalWorkspaceAsync(factory, profile, "Concurrent workspace");
            else
            {
                await using var db = factory.CreateDbContext();
                db.WorkspaceMembers.Add(new() { WorkspaceId = workspace, Role = "Member", UserProfile = new() { Provider = "test", SubjectId = "other" } });
                await db.SaveChangesAsync();
            }
        });
        var service = CreateService(factory, new CurrentUser("kanban", "profile:1", "Test", "test@example.com", profile), new RecordingUserActivityTracker(), billing: gate);
        var exception = await Assert.ThrowsAsync<WorkspaceException>(() => service.RestoreWorkspaceAsync(workspace));
        Assert.Equal(WorkspaceException.RestoreStateChanged, exception.Code);
        await using var verify = factory.CreateDbContext();
        Assert.NotNull((await verify.Workspaces.FindAsync(workspace))!.ArchivedAt);
    }

    private static IBillingFeatureGate RestoreGate(Func<string, object?[]?, Task> callback)
    {
        var gate = System.Reflection.DispatchProxy.Create<IBillingFeatureGate, GateProxy>();
        ((GateProxy)gate).Handler = (method, args) => callback(method.Name, args);
        return gate;
    }

    [Fact]
    public async Task GetWorkspaceAsync_ExistingProfileIdUsesReadOnlySessionPath()
    {
        using var dbFactory = new TestDbFactory();
        var lastSeenAt = DateTimeOffset.Parse("2026-06-20T12:00:00+00:00");
        var (workspaceId, _) = await SeedWorkspaceAsync(dbFactory, lastSeenAt);
        var tracker = new RecordingUserActivityTracker();
        var service = CreateService(
            dbFactory,
            new CurrentUser("kanban", "profile:1", "Changed Name", "changed@example.com", 1),
            tracker);

        var session = await service.GetWorkspaceAsync(workspaceId);

        Assert.Equal(1, session.UserProfileId);
        Assert.Equal(workspaceId, session.WorkspaceId);
        Assert.Equal([1], tracker.RecordedUserProfileIds);
        await using var db = dbFactory.CreateDbContext();
        var user = await db.UserProfiles.SingleAsync(user => user.Id == 1);
        Assert.Equal("Existing User", user.DisplayName);
        Assert.Equal("existing@example.com", user.Email);
        Assert.Equal(lastSeenAt, user.LastSeenAt);
    }

    [Fact]
    public async Task GetOrCreateDefaultWorkspaceAsync_ExistingMembershipDoesNotCreateOrWrite()
    {
        using var dbFactory = new TestDbFactory();
        var lastSeenAt = DateTimeOffset.Parse("2026-06-20T12:00:00+00:00");
        var (workspaceId, _) = await SeedWorkspaceAsync(dbFactory, lastSeenAt);
        var tracker = new RecordingUserActivityTracker();
        var service = CreateService(
            dbFactory,
            new CurrentUser("kanban", "profile:1", "Changed Name", "changed@example.com", 1),
            tracker);

        var session = await service.GetOrCreateDefaultWorkspaceAsync();

        Assert.Equal(workspaceId, session.WorkspaceId);
        Assert.Equal([1], tracker.RecordedUserProfileIds);
        await using var db = dbFactory.CreateDbContext();
        Assert.Equal(1, await db.UserProfiles.CountAsync());
        Assert.Equal(1, await db.Workspaces.CountAsync());
        var user = await db.UserProfiles.SingleAsync();
        Assert.Equal("Existing User", user.DisplayName);
        Assert.Equal("existing@example.com", user.Email);
        Assert.Equal(lastSeenAt, user.LastSeenAt);
    }

    [Fact]
    public async Task GetOrCreateDefaultWorkspaceAsync_FirstTimeUserCreatesOneWorkspace()
    {
        using var dbFactory = new TestDbFactory();
        var emailOutbox = new RecordingTransactionalEmailOutbox();
        var service = CreateService(
            dbFactory,
            new CurrentUser("microsoft", "first-time", "First User", "first@example.com"),
            new RecordingUserActivityTracker(),
            emailOutbox);

        var session = await service.GetOrCreateDefaultWorkspaceAsync();

        await using var db = dbFactory.CreateDbContext();
        var user = await db.UserProfiles.SingleAsync();
        var workspace = await db.Workspaces.SingleAsync();
        var membership = await db.WorkspaceMembers.SingleAsync();
        Assert.Equal(user.Id, session.UserProfileId);
        Assert.Equal(workspace.Id, session.WorkspaceId);
        Assert.Equal("Default Workspace", workspace.Name);
        Assert.Equal("Default Workspace", session.WorkspaceName);
        Assert.Equal(user.Id, membership.UserProfileId);
        Assert.Equal(workspace.Id, membership.WorkspaceId);
        var email = Assert.Single(emailOutbox.Requests);
        Assert.Equal(TransactionalEmailTemplate.AccountCreated, email.Template);
        Assert.Equal("first@example.com", email.RecipientEmail);
        Assert.Equal(user.Id, email.UserProfileId);
    }

    [Fact]
    public async Task GetOrCreateDefaultWorkspaceAsync_ConcurrentFirstTimeRequestsCreateOneWorkspace()
    {
        using var dbFactory = new TestDbFactory();
        var service = CreateService(
            dbFactory,
            new CurrentUser("microsoft", "concurrent-user", "Concurrent User", "concurrent@example.com"),
            new RecordingUserActivityTracker());

        var sessions = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => service.GetOrCreateDefaultWorkspaceAsync()));

        Assert.Single(sessions.Select(session => session.UserProfileId).Distinct());
        Assert.Single(sessions.Select(session => session.WorkspaceId).Distinct());
        await using var db = dbFactory.CreateDbContext();
        Assert.Equal(1, await db.UserProfiles.CountAsync());
        Assert.Equal(1, await db.Workspaces.CountAsync());
        Assert.Equal(1, await db.WorkspaceMembers.CountAsync());
    }

    [Fact]
    public async Task GetWorkspaceAsync_ResolvesLegacyProviderSubjectWhenProfileIdIsMissing()
    {
        using var dbFactory = new TestDbFactory();
        var (workspaceId, _) = await SeedWorkspaceAsync(dbFactory, DateTimeOffset.Parse("2026-06-20T12:00:00+00:00"));
        var service = CreateService(
            dbFactory,
            new CurrentUser("kanban", "profile:1", "Existing User", "existing@example.com"),
            new RecordingUserActivityTracker());

        var session = await service.GetWorkspaceAsync(workspaceId);

        Assert.Equal(1, session.UserProfileId);
        Assert.Equal(workspaceId, session.WorkspaceId);
    }

    [Fact]
    public async Task ArchiveWorkspaceAsync_SuspendsScheduledAndCancelsProcessingRemindersAtomically()
    {
        using var dbFactory = new TestDbFactory();
        var now = DateTimeOffset.Parse("2026-07-19T16:00:00+00:00");
        var (workspaceId, userProfileId) = await SeedWorkspaceAsync(dbFactory, now.AddDays(-1));
        var archivedTaskId = await SeedReminderWorkspaceAsync(dbFactory, workspaceId, userProfileId, now.AddHours(2));
        var activeWorkspaceId = await SeedAdditionalWorkspaceAsync(dbFactory, userProfileId, "Still Active");

        await using (var db = dbFactory.CreateDbContext())
        {
            db.TaskReminderJobs.AddRange(
                CreateReminderJob(userProfileId, workspaceId, archivedTaskId, now.AddHours(1), NotificationConstants.ReminderStatusScheduled),
                CreateReminderJob(userProfileId, workspaceId, archivedTaskId, now.AddHours(1), NotificationConstants.ReminderStatusProcessing),
                CreateReminderJob(userProfileId, activeWorkspaceId, archivedTaskId, now.AddHours(1), NotificationConstants.ReminderStatusScheduled));
            await db.SaveChangesAsync();
        }

        var service = CreateService(
            dbFactory,
            new CurrentUser("kanban", "profile:1", "Existing User", "existing@example.com", userProfileId),
            new RecordingUserActivityTracker(),
            timeProvider: new FixedTimeProvider(now));

        await service.ArchiveWorkspaceAsync(workspaceId);

        await using var verify = dbFactory.CreateDbContext();
        Assert.NotNull((await verify.Workspaces.FindAsync(workspaceId))!.ArchivedAt);
        var jobs = await verify.TaskReminderJobs.OrderBy(job => job.Id).ToListAsync();
        Assert.Equal(NotificationConstants.ReminderStatusSuspendedWorkspace, jobs[0].Status);
        Assert.Null(jobs[0].CanceledAt);
        Assert.Equal(string.Empty, jobs[0].LockedBy);
        Assert.Equal(NotificationConstants.ReminderStatusCanceled, jobs[1].Status);
        Assert.NotNull(jobs[1].CanceledAt);
        Assert.Equal(NotificationConstants.ReminderErrorWorkspaceArchivedDuringProcessing, jobs[1].LastErrorCode);
        Assert.Equal(NotificationConstants.ReminderStatusScheduled, jobs[2].Status);
    }

    [Fact]
    public async Task RestoreWorkspaceAsync_ResumesOnlyFutureEligibleSuspendedReminders()
    {
        using var dbFactory = new TestDbFactory();
        var now = DateTimeOffset.Parse("2026-07-19T16:00:00+00:00");
        var (workspaceId, userProfileId) = await SeedWorkspaceAsync(dbFactory, now.AddDays(-1));
        var futureTaskId = await SeedReminderWorkspaceAsync(dbFactory, workspaceId, userProfileId, now.AddHours(2));
        var expiredTaskId = await SeedTaskOnExistingBoardAsync(dbFactory, futureTaskId, now.AddMinutes(-1));

        await using (var db = dbFactory.CreateDbContext())
        {
            var workspace = await db.Workspaces.FindAsync(workspaceId);
            workspace!.ArchivedAt = now.AddMinutes(-30);
            db.TaskReminderJobs.AddRange(
                CreateReminderJob(userProfileId, workspaceId, futureTaskId, now.AddMinutes(-10), NotificationConstants.ReminderStatusSuspendedWorkspace, attemptCount: 2),
                CreateReminderJob(userProfileId, workspaceId, expiredTaskId, now.AddMinutes(-20), NotificationConstants.ReminderStatusSuspendedWorkspace));
            await db.SaveChangesAsync();
        }

        var service = CreateService(
            dbFactory,
            new CurrentUser("kanban", "profile:1", "Existing User", "existing@example.com", userProfileId),
            new RecordingUserActivityTracker(),
            timeProvider: new FixedTimeProvider(now));

        await service.RestoreWorkspaceAsync(workspaceId);

        await using var verify = dbFactory.CreateDbContext();
        Assert.Null((await verify.Workspaces.FindAsync(workspaceId))!.ArchivedAt);
        var jobs = await verify.TaskReminderJobs.OrderBy(job => job.Id).ToListAsync();
        Assert.Equal(NotificationConstants.ReminderStatusScheduled, jobs[0].Status);
        Assert.Equal(now.UtcDateTime, jobs[0].NextAttemptAt);
        Assert.Equal(2, jobs[0].AttemptCount);
        Assert.Equal(NotificationConstants.ReminderStatusCanceled, jobs[1].Status);
        Assert.Equal(NotificationConstants.ReminderErrorWorkspaceRestoreExpired, jobs[1].LastErrorCode);
    }

    [Fact]
    public async Task ArchiveWorkspaceAsync_LastWorkspaceDoesNotChangeReminderState()
    {
        using var dbFactory = new TestDbFactory();
        var now = DateTimeOffset.Parse("2026-07-19T16:00:00+00:00");
        var (workspaceId, userProfileId) = await SeedWorkspaceAsync(dbFactory, now.AddDays(-1));
        var taskId = await SeedReminderWorkspaceAsync(dbFactory, workspaceId, userProfileId, now.AddHours(2));
        await using (var db = dbFactory.CreateDbContext())
        {
            db.TaskReminderJobs.Add(CreateReminderJob(userProfileId, workspaceId, taskId, now.AddHours(1), NotificationConstants.ReminderStatusScheduled));
            await db.SaveChangesAsync();
        }

        var service = CreateService(
            dbFactory,
            new CurrentUser("kanban", "profile:1", "Existing User", "existing@example.com", userProfileId),
            new RecordingUserActivityTracker(),
            timeProvider: new FixedTimeProvider(now));

        var error = await Assert.ThrowsAsync<WorkspaceException>(() => service.ArchiveWorkspaceAsync(workspaceId));

        Assert.Equal(WorkspaceException.LastWorkspace, error.Code);
        await using var verify = dbFactory.CreateDbContext();
        Assert.Null((await verify.Workspaces.FindAsync(workspaceId))!.ArchivedAt);
        Assert.Equal(NotificationConstants.ReminderStatusScheduled, (await verify.TaskReminderJobs.SingleAsync()).Status);
    }

    private static WorkspaceProvisioningService CreateService(
        IDbContextFactory<KanbanDbContext> dbFactory,
        CurrentUser currentUser,
        IUserActivityTracker activityTracker,
        ITransactionalEmailOutbox? emailOutbox = null,
        TimeProvider? timeProvider = null,
        IBillingFeatureGate? billing = null) =>
        new(
            dbFactory,
            new FixedCurrentUserAccessor(currentUser),
            activityTracker,
            emailOutbox ?? new RecordingTransactionalEmailOutbox(),
            billing ?? new BillingFeatureGate(new NullBillingGateway()),
            new WorkspaceOwnerAuthorizationService(new FixedCurrentUserAccessor(currentUser)),
            new TaskReminderJobService(timeProvider ?? TimeProvider.System),
            new NoOpTaskReminderWakeupScheduler(),
            timeProvider ?? TimeProvider.System);

    private static async Task<int> SeedAdditionalWorkspaceAsync(TestDbFactory dbFactory, int userProfileId, string name)
    {
        await using var db = dbFactory.CreateDbContext();
        var workspace = new WorkspaceEntity { Name = name, Slug = Guid.NewGuid().ToString("N") };
        db.WorkspaceMembers.Add(new WorkspaceMemberEntity { Workspace = workspace, UserProfileId = userProfileId, Role = "Owner" });
        await db.SaveChangesAsync();
        return workspace.Id;
    }

    private static async Task<int> SeedReminderWorkspaceAsync(
        TestDbFactory dbFactory,
        int workspaceId,
        int userProfileId,
        DateTimeOffset dueAt)
    {
        await using var db = dbFactory.CreateDbContext();
        var board = new BoardEntity { WorkspaceId = workspaceId, Name = "Reminder Board", Notes = string.Empty };
        var task = new TaskEntity { Board = board, Title = "Reminder Task", Category = "Open", DueAt = dueAt, ReminderOffsetMinutes = 0 };
        db.Tasks.Add(task);
        await db.SaveChangesAsync();
        return task.Id;
    }

    private static async Task<int> SeedTaskOnExistingBoardAsync(TestDbFactory dbFactory, int existingTaskId, DateTimeOffset dueAt)
    {
        await using var db = dbFactory.CreateDbContext();
        var boardId = await db.Tasks.Where(task => task.Id == existingTaskId).Select(task => task.BoardId).SingleAsync();
        var task = new TaskEntity { BoardId = boardId, Title = "Expired Reminder", Category = "Open", DueAt = dueAt, ReminderOffsetMinutes = 0 };
        db.Tasks.Add(task);
        await db.SaveChangesAsync();
        return task.Id;
    }

    private static TaskReminderJobEntity CreateReminderJob(
        int userProfileId,
        int workspaceId,
        int taskId,
        DateTimeOffset notifyAt,
        string status,
        int attemptCount = 0) =>
        new()
        {
            UserProfileId = userProfileId,
            WorkspaceId = workspaceId,
            TaskId = taskId,
            NotifyAt = notifyAt.UtcDateTime,
            DueAt = notifyAt.AddHours(1).UtcDateTime,
            Status = status,
            AttemptCount = attemptCount,
            NextAttemptAt = notifyAt.UtcDateTime,
            LockedBy = status == NotificationConstants.ReminderStatusProcessing ? "worker" : string.Empty,
            LockedUntil = status == NotificationConstants.ReminderStatusProcessing ? notifyAt.AddMinutes(5).UtcDateTime : null,
            CreatedAt = notifyAt.UtcDateTime,
            UpdatedAt = notifyAt.UtcDateTime
        };

    private static async Task<(int WorkspaceId, int UserProfileId)> SeedWorkspaceAsync(
        TestDbFactory dbFactory,
        DateTimeOffset lastSeenAt)
    {
        await using var db = dbFactory.CreateDbContext();
        var user = new UserProfileEntity
        {
            Id = 1,
            Provider = "kanban",
            SubjectId = "profile:1",
            DisplayName = "Existing User",
            Email = "existing@example.com",
            LastSeenAt = lastSeenAt
        };
        var workspace = new WorkspaceEntity
        {
            Name = "Existing Workspace",
            Slug = "existing-workspace"
        };
        db.UserProfiles.Add(user);
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync();
        db.WorkspaceMembers.Add(new WorkspaceMemberEntity
        {
            UserProfileId = user.Id,
            WorkspaceId = workspace.Id,
            Role = "Owner"
        });
        await db.SaveChangesAsync();
        return (workspace.Id, user.Id);
    }

    private sealed class RecordingUserActivityTracker : IUserActivityTracker
    {
        public List<int> RecordedUserProfileIds { get; } = [];

        public Task RecordSeenAsync(int userProfileId, CancellationToken cancellationToken = default)
        {
            RecordedUserProfileIds.Add(userProfileId);
            return Task.CompletedTask;
        }
    }

    private sealed class FixedCurrentUserAccessor(CurrentUser currentUser) : ICurrentUserAccessor
    {
        public CurrentUser GetCurrentUser() => currentUser;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

public sealed class UserActivityTrackerTests
{
    [Fact]
    public async Task RecordSeenAsync_ThrottlesLastSeenUpdates()
    {
        using var dbFactory = new TestDbFactory();
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-06-20T12:00:00+00:00"));
        await SeedUserAsync(dbFactory, clock.GetUtcNow() - TimeSpan.FromHours(1));
        var tracker = CreateTracker(dbFactory, clock);

        await tracker.RecordSeenAsync(1);

        var firstValue = await ReadLastSeenAtAsync(dbFactory);
        Assert.Equal(clock.GetUtcNow(), firstValue);

        clock.Advance(TimeSpan.FromMinutes(1));
        await tracker.RecordSeenAsync(1);

        Assert.Equal(firstValue, await ReadLastSeenAtAsync(dbFactory));

        clock.Advance(TimeSpan.FromMinutes(10));
        await tracker.RecordSeenAsync(1);

        Assert.Equal(clock.GetUtcNow(), await ReadLastSeenAtAsync(dbFactory));
    }

    [Fact]
    public async Task RecordSeenAsync_DoesNotFailCallerWhenUpdateFails()
    {
        var tracker = CreateTracker(new ThrowingDbContextFactory(), new ManualTimeProvider(DateTimeOffset.UtcNow));

        var error = await Record.ExceptionAsync(() => tracker.RecordSeenAsync(1));
        Assert.Null(error);
    }

    private static UserActivityTracker CreateTracker(IDbContextFactory<KanbanDbContext> dbFactory, TimeProvider clock) =>
        new(
            dbFactory,
            Options.Create(new UserActivityOptions { LastSeenUpdateInterval = TimeSpan.FromMinutes(10) }),
            clock,
            NullLogger<UserActivityTracker>.Instance);

    private static async Task SeedUserAsync(TestDbFactory dbFactory, DateTimeOffset lastSeenAt)
    {
        await using var db = dbFactory.CreateDbContext();
        db.UserProfiles.Add(new UserProfileEntity
        {
            Id = 1,
            Provider = "kanban",
            SubjectId = "profile:1",
            DisplayName = "Activity User",
            Email = "activity@example.com",
            LastSeenAt = lastSeenAt
        });
        await db.SaveChangesAsync();
    }

    private static async Task<DateTimeOffset> ReadLastSeenAtAsync(TestDbFactory dbFactory)
    {
        await using var db = dbFactory.CreateDbContext();
        return await db.UserProfiles.Where(user => user.Id == 1).Select(user => user.LastSeenAt).SingleAsync();
    }

    private sealed class ManualTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan value) => _utcNow += value;
    }

    private sealed class ThrowingDbContextFactory : IDbContextFactory<KanbanDbContext>
    {
        public KanbanDbContext CreateDbContext() => throw new InvalidOperationException("Database unavailable.");
    }
}
