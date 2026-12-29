using KanbanTasker.Application.Announcements;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.DataAccess.Repositories.Ef;
using KanbanTasker.Shared.Dto;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace KanbanTasker.Application.Tests.Announcements;

public sealed class AppAnnouncementServiceTests
{
    [Fact]
    public async Task GetAdminListAsync_OrdersFileBackedSqliteByInstantThenIdWithoutFilteringRows()
    {
        var path = Path.GetTempFileName();
        try
        {
            await using var fixture = await AnnouncementFixture.CreateAsync("free", databasePath: path);
            var admin = fixture.CreateService(new NullBillingGateway(), new AdminActor());
            var instant = fixture.Now.AddHours(-3);
            var latest = Active("Latest", "personal", "info", fixture.Now.AddHours(-1));
            var first = Active("First tied", "free", "critical", fixture.Now.AddHours(1));
            var second = Active("Second tied", "all", "warning", fixture.Now.AddMinutes(-5), archivedAt: fixture.Now);
            var oldest = Active("Oldest", "all", "critical", fixture.Now.AddMinutes(-1));

            // The offsets defeat wall-clock sorting. A single tick also distinguishes the newest row.
            latest.CreatedAt = instant.AddTicks(1).ToOffset(TimeSpan.FromHours(-4));
            first.CreatedAt = instant.ToOffset(TimeSpan.FromHours(5));
            second.CreatedAt = instant;
            oldest.CreatedAt = instant.AddTicks(-1).ToOffset(TimeSpan.FromHours(10));
            await fixture.SeedAnnouncementsAsync(latest, first, second, oldest);

            var rows = await admin.GetAdminListAsync();

            Assert.Equal([latest.Id, second.Id, first.Id, oldest.Id], rows.Select(x => x.Id));
            Assert.Equal(latest.CreatedAt, rows[0].CreatedAt);
            Assert.Equal("personal", rows[0].Audience);
            Assert.Equal(fixture.Now, rows[1].ArchivedAt);
            Assert.Equal(first.StartsAt, rows[2].StartsAt);
            await using var db = await fixture.Factory.CreateDbContextAsync();
            Assert.Equal(4, await db.AppAnnouncements.CountAsync());
            Assert.Equal("announcements.list", (await db.AdminAuditEvents.SingleAsync()).Action);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("free", "free", "personal", "studio_yearly")]
    [InlineData("personal_monthly", "personal", "free", "free")]
    [InlineData("studio_yearly", "personal", "free", "free")]
    public async Task BillingRoundTripRetainsTargetsAndPriorDismissal(
        string plan, string target, string other, string alternatePlan)
    {
        await using var fixture = await AnnouncementFixture.CreateAsync(plan);
        var starts = fixture.Now.AddMinutes(-10);
        var ends = fixture.Now.AddHours(1);
        var enabled = fixture.Service;

        Task<AppAnnouncementAdminDto> Create(string title, string audience,
            DateTimeOffset? start = null, DateTimeOffset? end = null) =>
            enabled.CreateAsync(new()
            {
                Title = title, Body = "Content", Audience = audience,
                StartsAt = start ?? starts, EndsAt = end ?? ends
            });

        static async Task AssertDelivered(AppAnnouncementService service, params long[] ids)
        {
            var active = await service.GetActiveAsync();
            Assert.Equal(ids.OrderBy(x => x), active.Select(x => x.Id).OrderBy(x => x));
        }

        // Snapshot the original rows directly, including the dismissed and archived rows.
        async Task<AppAnnouncementEntity[]> ReadRows()
        {
            await using var snapshot = await fixture.Factory.CreateDbContextAsync();
            return await snapshot.AppAnnouncements.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync();
        }

        var everyone = await Create("General", "all");
        var retained = await Create("Keep this audience", target);
        var dismissed = await Create("Already dismissed", target);
        var archived = await Create("Archive during outage", target);
        var opposite = await Create("Other audience", other);
        var future = await Create("Future", target, fixture.Now.AddMinutes(30));
        var expired = await Create("Expired", target, starts, fixture.Now.AddMinutes(-1));

        await AssertDelivered(enabled, everyone.Id, retained.Id, dismissed.Id, archived.Id);
        await enabled.DismissAsync(dismissed.Id);
        await AssertDelivered(enabled, everyone.Id, retained.Id, archived.Id);
        var before = await ReadRows();
        Assert.Equal(7, before.Length);
        Assert.Contains(before, x => x.Id == future.Id);
        Assert.Contains(before, x => x.Id == expired.Id);

        var disabled = fixture.CreateService(new NullBillingGateway(new CommunityFeatures(false, true, 0, 0)));
        await AssertDelivered(disabled, everyone.Id);
        await disabled.UpdateAsync(retained.Id, new() { Title = "Edited while disabled" });
        await disabled.UpdateAsync(dismissed.Id, new() { Audience = target, Body = "Edited after dismissal" });
        await disabled.UpdateAsync(opposite.Id, new() { Audience = other, Body = "Edited alternate" });
        await disabled.ArchiveAsync(archived.Id);
        await Assert.ThrowsAsync<ArgumentException>(() => disabled.UpdateAsync(retained.Id, new() { Audience = other }));
        await Assert.ThrowsAsync<ArgumentException>(() => disabled.UpdateAsync(everyone.Id, new() { Audience = target }));
        await Assert.ThrowsAsync<ArgumentException>(() => disabled.CreateAsync(new()
            { Title = "Rejected", Body = "No new targeting", Audience = target }));
        await AssertDelivered(disabled, everyone.Id);

        var offGateway = new FakeBillingGateway(plan, false);
        await AssertDelivered(fixture.CreateService(offGateway), everyone.Id);
        Assert.Equal(0, offGateway.StatusCalls);

        var savedList = await disabled.GetAdminListAsync();
        Assert.Equal(before.Reverse().Select(x => (x.Id, x.Audience)), savedList.Select(x => (x.Id, x.Audience)));

        // The paged admin endpoint must also retain the hidden targets.
        var admin = new EfAdminReadRepository(
            fixture.Factory, new AdminActor(), new FixedTimeProvider(fixture.Now));
        var page1 = await admin.AnnouncementsAsync(null, null, 4, default);
        var page2 = await admin.AnnouncementsAsync(null, page1.NextCursor, 4, default);
        Assert.NotNull(page1.NextCursor);
        Assert.Null(page2.NextCursor);
        Assert.Equal(before.Select(x => (x.Id, x.Audience)),
            page1.Items.Concat(page2.Items).OrderBy(x => x.Id).Select(x => (x.Id, x.Audience)));
        var saved = await admin.AnnouncementAsync(retained.Id, default);
        Assert.NotNull(saved);
        Assert.Equal("Edited while disabled", saved.Title);
        Assert.Equal(target, saved.Audience);
        var activeWindow = await admin.AnnouncementsAsync("active", null, 20, default);
        Assert.Equal(new[] { everyone.Id, retained.Id, dismissed.Id, opposite.Id }.OrderBy(x => x),
            activeWindow.Items.Select(x => x.Id).OrderBy(x => x));
        Assert.Equal(archived.Id, Assert.Single((await admin.AnnouncementsAsync("archived", null, 20, default)).Items).Id);

        var restored = fixture.CreateService(new FakeBillingGateway(plan, true));
        await AssertDelivered(restored, everyone.Id, retained.Id);
        var activeTarget = Assert.Single(await restored.GetActiveAsync(), a => a.Id == retained.Id);
        Assert.Equal("Edited while disabled", activeTarget.Title);
        Assert.Equal(target, activeTarget.Audience);
        var alternate = fixture.CreateService(new FakeBillingGateway(alternatePlan, true));
        await AssertDelivered(alternate, everyone.Id, opposite.Id);
        await AssertDelivered(restored, everyone.Id, retained.Id);

        var after = await ReadRows();
        Assert.Equal(before.Select(x => (x.Id, x.Audience, x.StartsAt, x.EndsAt, x.CreatedAt)),
            after.Select(x => (x.Id, x.Audience, x.StartsAt, x.EndsAt, x.CreatedAt)));
        Assert.Equal(archived.Id, Assert.Single(after, x => x.ArchivedAt != null).Id);
        Assert.Equal("Edited after dismissal", after.Single(x => x.Id == dismissed.Id).Body);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        var persisted = await db.AppAnnouncementDismissals.AsNoTracking().SingleAsync();
        Assert.Equal(1, persisted.UserProfileId);
        Assert.Equal(dismissed.Id, persisted.AnnouncementId);
        Assert.Equal(fixture.Now, persisted.DismissedAt);
    }

    private sealed class AdminActor : IAdminAuditContext
    {
        public AdminActorDto? Current => new("fixture", "fixture", "fixture");
    }

    [Fact]
    public async Task GetActiveAsync_FiltersByWindowArchiveDismissalAndAudience()
    {
        await using var fixture = await AnnouncementFixture.CreateAsync(planCode: "free");
        var now = fixture.Now;
        await fixture.SeedAnnouncementsAsync(
            Active("Active all", "all", "warning", now.AddHours(-2)),
            Active("Active free", "free", "critical", now.AddHours(-1)),
            Active("Active personal", "personal", "critical", now.AddHours(-1)),
            Active("Future", "all", "info", now.AddHours(1)),
            Active("Expired", "all", "info", now.AddHours(-3), now.AddHours(-1)),
            Active("Archived", "all", "info", now.AddHours(-1), archivedAt: now));

        var active = await fixture.Service.GetActiveAsync();

        Assert.Equal(["Active free", "Active all"], active.Select(item => item.Title));

        await fixture.Service.DismissAsync(active[0].Id);
        await fixture.Service.DismissAsync(active[0].Id);

        active = await fixture.Service.GetActiveAsync();

        Assert.Equal(["Active all"], active.Select(item => item.Title));
    }

    [Theory]
    [InlineData("personal_monthly", "personal")]
    [InlineData("studio_yearly", "personal")]
    [InlineData("FREE", "free")]
    public async Task EnabledBillingKeepsExistingAudienceKeysForCustomAndManagedPlans(string plan, string audience)
    {
        await using var fixture = await AnnouncementFixture.CreateAsync(plan);
        foreach (var key in new[] { "all", "free", "personal" })
        {
            var created = await fixture.Service.CreateAsync(new() { Title = key, Body = "Notice", Audience = key });
            Assert.Equal(key, created.Audience);
        }

        var active = await fixture.Service.GetActiveAsync();
        Assert.Equal([audience, "all"], active.Select(item => item.Audience));
    }

    [Theory]
    [InlineData("free", "personal")]
    [InlineData("personal", "free")]
    public async Task DisabledBillingPreservesExistingTargetsWithoutDeliveringOrAddingThem(string saved, string other)
    {
        await using var fixture = await AnnouncementFixture.CreateAsync("free", billingEnabled: false);
        var existing = Active("Existing", saved, "info", fixture.Now.AddHours(-1));
        await fixture.SeedAnnouncementsAsync(existing);
        var everyone = await fixture.Service.CreateAsync(new() { Title = "General", Body = "Notice" });
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.CreateAsync(
            new() { Title = "New", Body = "Notice", Audience = saved }));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.UpdateAsync(
            everyone.Id, new() { Audience = saved }));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.UpdateAsync(
            existing.Id, new() { Audience = other }));

        var edited = await fixture.Service.UpdateAsync(existing.Id, new() { Title = "Updated" });
        Assert.Equal(saved, edited.Audience);
        var resubmitted = await fixture.Service.UpdateAsync(existing.Id, new() { Audience = saved, Body = "New body" });
        Assert.Equal(saved, resubmitted.Audience);
        Assert.Equal(everyone.Id, Assert.Single(await fixture.Service.GetActiveAsync()).Id);
        Assert.Equal(0, fixture.Gateway.StatusCalls);
        var archived = await fixture.Service.ArchiveAsync(existing.Id);
        Assert.Equal(saved, archived.Audience);
        Assert.NotNull(archived.ArchivedAt);
    }

    [Fact]
    public async Task DisabledBillingCanExplicitlyRetargetASavedAnnouncementToEveryone()
    {
        await using var fixture = await AnnouncementFixture.CreateAsync("free", billingEnabled: false);
        var existing = Active("Existing", "personal", "info", fixture.Now.AddHours(-1));
        await fixture.SeedAnnouncementsAsync(existing);

        await fixture.Service.UpdateAsync(existing.Id, new() { Audience = "all" });

        Assert.Equal("all", Assert.Single(await fixture.Service.GetActiveAsync()).Audience);
    }

    [Fact]
    public async Task DismissAsync_RejectsNonDismissibleAnnouncements()
    {
        await using var fixture = await AnnouncementFixture.CreateAsync(planCode: "personal_monthly");
        await fixture.SeedAnnouncementsAsync(Active("Pinned", "all", "info", fixture.Now.AddMinutes(-1), dismissible: false));
        var announcement = (await fixture.Service.GetActiveAsync()).Single();

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.DismissAsync(announcement.Id));
    }

    [Fact]
    public async Task CreateAsync_RejectsUnsafeActionUrls()
    {
        await using var fixture = await AnnouncementFixture.CreateAsync(planCode: "personal_monthly");

        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.CreateAsync(new CreateAppAnnouncementRequestDto
        {
            Title = "Unsafe link",
            Body = "This should be rejected.",
            ActionText = "Open",
            ActionUrl = "http://example.com"
        }));
    }

    private static AppAnnouncementEntity Active(
        string title,
        string audience,
        string severity,
        DateTimeOffset startsAt,
        DateTimeOffset? endsAt = null,
        DateTimeOffset? archivedAt = null,
        bool dismissible = true) => new()
        {
            Title = title,
            Body = $"{title} body",
            Severity = severity,
            Placement = "banner",
            Audience = audience,
            StartsAt = startsAt,
            EndsAt = endsAt,
            Dismissible = dismissible,
            CreatedAt = startsAt,
            ArchivedAt = archivedAt
        };

    private sealed class AnnouncementFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private AnnouncementFixture(
            SqliteConnection connection,
            TestDbContextFactory factory,
            FakeBillingGateway gateway,
            DateTimeOffset now)
        {
            _connection = connection;
            Factory = factory;
            Gateway = gateway;
            Now = now;
            Service = CreateService(gateway);
        }

        public TestDbContextFactory Factory { get; }

        public AppAnnouncementService Service { get; }

        public FakeBillingGateway Gateway { get; }

        public DateTimeOffset Now { get; }

        public AppAnnouncementService CreateService(IBillingGateway gateway, IAdminAuditContext? audit = null) =>
            new(Factory, new FakeWorkspaceProvisioningService(), new FakeCurrentUserAccessor(),
                gateway, new FixedTimeProvider(Now), Options.Create(new AppAnnouncementOptions()),
                NullLogger<AppAnnouncementService>.Instance, audit);

        public static async Task<AnnouncementFixture> CreateAsync(
            string planCode, bool billingEnabled = true, string databasePath = ":memory:")
        {
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Pooling = false
            }.ToString());
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<KanbanDbContext>()
                .UseSqlite(connection)
                .Options;
            var factory = new TestDbContextFactory(options);
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.EnsureCreatedAsync();

            var profile = new UserProfileEntity
            {
                Id = 1,
                Provider = "Test",
                SubjectId = "user-1",
                DisplayName = "Test User",
                Email = "test@example.com"
            };
            var workspace = new WorkspaceEntity { Id = 1, Name = "Test Workspace", Slug = "test-workspace" };
            db.UserProfiles.Add(profile);
            db.Workspaces.Add(workspace);
            await db.SaveChangesAsync();

            var now = new DateTimeOffset(2026, 7, 7, 12, 0, 0, TimeSpan.Zero);
            var gateway = new FakeBillingGateway(planCode, billingEnabled);
            return new AnnouncementFixture(connection, factory, gateway, now);
        }

        public async Task SeedAnnouncementsAsync(params AppAnnouncementEntity[] announcements)
        {
            await using var db = await Factory.CreateDbContextAsync();
            db.AppAnnouncements.AddRange(announcements);
            await db.SaveChangesAsync();
        }

        public ValueTask DisposeAsync() => _connection.DisposeAsync();
    }

    private sealed class TestDbContextFactory(DbContextOptions<KanbanDbContext> options) : IDbContextFactory<KanbanDbContext>
    {
        public KanbanDbContext CreateDbContext() => new(options);

        public ValueTask<KanbanDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => ValueTask.FromResult(CreateDbContext());
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeWorkspaceProvisioningService : IWorkspaceProvisioningService
    {
        public Task<WorkspaceSession> GetOrCreateDefaultWorkspaceAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new WorkspaceSession(1, 1, "Test Workspace"));

        public Task<WorkspaceSession> GetDefaultWorkspaceAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new WorkspaceSession(1, 1, "Test Workspace"));

        public Task<int> GetOrProvisionUserProfileIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(1);

        public Task<WorkspaceSession> GetWorkspaceAsync(int workspaceId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new WorkspaceSession(1, workspaceId, "Test Workspace"));

        public Task<WorkspaceDto> GetWorkspaceDetailsAsync(int workspaceId, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WorkspaceDto>>([]);

        public Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(bool includeArchived, CancellationToken cancellationToken = default) =>
            GetWorkspacesAsync(cancellationToken);

        public Task<WorkspaceDto> CreateWorkspaceAsync(WorkspaceDto workspace, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<WorkspaceDto> UpdateWorkspaceAsync(int workspaceId, UpdateWorkspaceRequestDto workspace, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task ArchiveWorkspaceAsync(int workspaceId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<WorkspaceDto> RestoreWorkspaceAsync(int workspaceId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeCurrentUserAccessor : ICurrentUserAccessor
    {
        public CurrentUser GetCurrentUser() =>
            new("Test", "user-1", "Test User", "test@example.com", 1);
    }

    private sealed class FakeBillingGateway(string planCode, bool billingEnabled) : IBillingGateway
    {
        public bool IsEnabled => billingEnabled;
        public int StatusCalls { get; private set; }

        public Task<BillingStatus> GetStatusAsync(string accountId, CancellationToken cancellationToken = default) =>
            GetStatusAsync(accountId, false, cancellationToken);

        public Task<BillingStatus> GetStatusAsync(string accountId, bool forceRefresh, CancellationToken cancellationToken = default)
        {
            StatusCalls++;
            return Task.FromResult(new BillingStatus("kanban_tasker", accountId, planCode, "active", null, false, "test"));
        }

        public Task<IReadOnlyList<BillingPlan>> GetPlansAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingEntitlements> GetEntitlementsAsync(string accountId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingEntitlements> GetEntitlementsAsync(string accountId, bool forceRefresh, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingCheckoutResponse> CreateCheckoutSessionAsync(string accountId, string email, string displayName, BillingCheckoutRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingCheckoutFinalizeResponse> FinalizeCheckoutSessionAsync(string accountId, BillingCheckoutFinalizeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingPortalResponse> CreatePortalSessionAsync(string accountId, BillingPortalRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task UpdateAccountContactAsync(string accountId, string email, string displayName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingUsageQuoteResponse> QuoteUsageAsync(string accountId, BillingUsageQuoteRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingUsageReserveResponse> ReserveUsageAsync(string accountId, BillingUsageReserveRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingUsageCommitResponse> CommitUsageAsync(BillingUsageCommitRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ReleaseUsageAsync(BillingUsageReleaseRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingUsageSummary> GetUsageSummaryAsync(string accountId, string? meterCode = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AppleTransactionVerifyResponse> VerifyAppleTransactionAsync(string accountId, string email, string displayName, AppleTransactionVerifyRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingAccountDeletionResultDto> DeleteAccountAsync(string accountId, BillingAccountDeletionRequestDto request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
