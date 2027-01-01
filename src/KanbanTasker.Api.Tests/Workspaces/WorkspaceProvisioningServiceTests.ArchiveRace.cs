using System.Diagnostics.Metrics;
using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Notifications;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace KanbanTasker.Api.Tests;

public sealed partial class WorkspaceProvisioningServiceTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 0)]
    public async Task OnlyCommittedArchivesCountSuspendedReminders(int failures, int expected)
    {
        using var factory = new TestDbFactory();
        var now = DateTimeOffset.UtcNow;
        var (workspace, profile) = await SeedWorkspaceAsync(factory, now);
        await SeedAdditionalWorkspaceAsync(factory, profile, "Other workspace");
        var task = await SeedReminderWorkspaceAsync(factory, workspace, profile, now.AddHours(2));
        await using (var seed = factory.CreateDbContext())
        {
            seed.TaskReminderJobs.Add(CreateReminderJob(profile, workspace, task, now.AddHours(1),
                NotificationConstants.ReminderStatusScheduled));
            await seed.SaveChangesAsync();
        }
        var service = ArchiveService(factory, profile, new ArchiveWriteFault(PostgresErrorCodes.SerializationFailure, failures));
        var currentTest = new AsyncLocal<bool> { Value = true };
        long reported = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, subscriber) =>
        {
            if (instrument.Name == "kanban_reminder_jobs_total") subscriber.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, count, tags, _) =>
        {
            if (!currentTest.Value) return;
            foreach (var tag in tags)
                if (tag.Key == "status" && tag.Value is "workspace_archived") reported += count;
        });
        listener.Start();

        var error = await Record.ExceptionAsync(() => service.ArchiveWorkspaceAsync(workspace));

        Assert.Equal(expected, reported);
        await using var verify = factory.CreateDbContext();
        var job = await verify.TaskReminderJobs.SingleAsync();
        if (expected == 1)
        {
            Assert.Null(error);
            Assert.Equal(NotificationConstants.ReminderStatusSuspendedWorkspace, job.Status);
        }
        else
        {
            Assert.IsType<PostgresException>(error?.GetBaseException());
            Assert.Equal(NotificationConstants.ReminderStatusScheduled, job.Status);
        }
    }

    [Theory]
    [InlineData(PostgresErrorCodes.SerializationFailure, 1, 2)]
    [InlineData(PostgresErrorCodes.DeadlockDetected, 2, 3)]
    [InlineData(PostgresErrorCodes.SerializationFailure, 3, 3)]
    [InlineData(PostgresErrorCodes.ConnectionFailure, 1, 1)]
    [InlineData(PostgresErrorCodes.UniqueViolation, 1, 1)]
    public async Task ArchiveRetriesOnlyConfirmedAbortsWithFreshTransactions(string code, int failures, int attempts)
    {
        using var factory = new TestDbFactory();
        var (workspace, profile) = await SeedWorkspaceAsync(factory, DateTimeOffset.UtcNow);
        var other = await SeedAdditionalWorkspaceAsync(factory, profile, "Other workspace");
        var fault = new ArchiveWriteFault(code, failures);
        var service = ArchiveService(factory, profile, fault);

        var error = await Record.ExceptionAsync(() => service.ArchiveWorkspaceAsync(workspace));

        Assert.Equal(attempts, fault.Attempts);
        Assert.Equal(attempts, fault.ContextIds.Count);
        await using var db = factory.CreateDbContext();
        var archived = (await db.Workspaces.FindAsync(workspace))!.ArchivedAt;
        if (failures < attempts)
        {
            Assert.Null(error);
            Assert.NotNull(archived);
        }
        else
        {
            Assert.Equal(code, Assert.IsType<PostgresException>(error?.GetBaseException()).SqlState);
            Assert.Null(archived);
        }
        Assert.Null((await db.Workspaces.FindAsync(other))!.ArchivedAt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ArchiveRechecksOwnershipAndLastWorkspaceAfterConflict(bool removeOwner)
    {
        using var factory = new TestDbFactory();
        var (workspace, profile) = await SeedWorkspaceAsync(factory, DateTimeOffset.UtcNow);
        var other = await SeedAdditionalWorkspaceAsync(factory, profile, "Other workspace");
        var fault = new ArchiveWriteFault(PostgresErrorCodes.SerializationFailure, 1);
        var service = ArchiveService(factory, profile, fault, db =>
        {
            if (removeOwner)
                db.WorkspaceMembers.Where(m => m.WorkspaceId == workspace).ExecuteDelete();
            else
                db.Workspaces.Where(w => w.Id == other).ExecuteUpdate(setters =>
                    setters.SetProperty(w => w.ArchivedAt, DateTimeOffset.UtcNow));
        });

        var error = await Assert.ThrowsAsync<WorkspaceException>(() => service.ArchiveWorkspaceAsync(workspace));

        Assert.Equal(removeOwner ? WorkspaceException.NotFound : WorkspaceException.LastWorkspace, error.Code);
        Assert.Equal(1, fault.Attempts);
        await using var verify = factory.CreateDbContext();
        Assert.Null((await verify.Workspaces.FindAsync(workspace))!.ArchivedAt);
    }

    private static WorkspaceProvisioningService ArchiveService(TestDbFactory factory, int profile,
        ArchiveWriteFault fault, Action<KanbanDbContext>? beforeRetry = null) =>
        CreateService(new ArchiveDbFactory(factory, fault, beforeRetry),
            new CurrentUser("kanban", "profile:1", "Test", "test@example.com", profile),
            new RecordingUserActivityTracker());

    private sealed class ArchiveDbFactory(TestDbFactory factory, ArchiveWriteFault fault,
        Action<KanbanDbContext>? beforeRetry) : IDbContextFactory<KanbanDbContext>
    {
        public KanbanDbContext CreateDbContext()
        {
            using var seed = factory.CreateDbContext();
            if (fault.Attempts == 1) beforeRetry?.Invoke(seed);
            return new(new DbContextOptionsBuilder<KanbanDbContext>()
                .UseSqlite(seed.Database.GetConnectionString()).AddInterceptors(fault).Options);
        }
    }

    // Fail after the SQL has executed but before the outer transaction commits.
    private sealed class ArchiveWriteFault(string code, int failures) : SaveChangesInterceptor
    {
        public HashSet<Guid> ContextIds { get; } = [];
        public int Attempts { get; private set; }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            ContextIds.Add(eventData.Context!.ContextId.InstanceId);
            if (++Attempts <= failures)
                throw new InvalidOperationException("Provider failure", new DbUpdateException("Write failed",
                    new PostgresException("Simulated conflict", "ERROR", "ERROR", code)));
            return ValueTask.FromResult(result);
        }
    }
}
