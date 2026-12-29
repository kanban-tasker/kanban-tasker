using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Email;
using KanbanTasker.Application.Feedback;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Shared.Dto;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace KanbanTasker.Application.Tests.Feedback;

public sealed class UserFeedbackServiceTests
{
    [Fact]
    public async Task SubmitAsync_RejectsDeletingActorWithoutFeedbackOrEmail()
    {
        await using var fixture = await FeedbackFixture.CreateAsync();
        await using var db = await fixture.Factory.CreateDbContextAsync();
        await db.UserProfiles.ExecuteUpdateAsync(setters => setters.SetProperty(profile => profile.DeletionRequestedAt, DateTimeOffset.UtcNow));
        await Assert.ThrowsAsync<KanbanTasker.Application.Account.AccountDeletionPendingException>(() =>
            fixture.Service.SubmitAsync(new() { Category = "bug", Message = "Rejected during deletion." }));
        Assert.Empty(await db.UserFeedback.ToListAsync());
        Assert.Empty(fixture.EmailOutbox.Requests);
    }

    [Fact]
    public async Task SubmitAsync_StoresFeedbackAndQueuesSupportEmail()
    {
        await using var fixture = await FeedbackFixture.CreateAsync();

        var feedback = await fixture.Service.SubmitAsync(new SubmitUserFeedbackRequestDto
        {
            Category = "bug",
            Message = "The board flickered when I opened a task.",
            CanContact = true,
            WorkspaceId = 1,
            ClientKind = "react",
            AppVersion = "1.2.3",
            PageOrView = "/boards/1",
            OsOrBrowser = "Chrome on Windows"
        });

        Assert.Equal("bug", feedback.Category);
        Assert.Equal("The board flickered when I opened a task.", feedback.Message);
        Assert.Equal("new", feedback.Status);
        Assert.Equal("profile@example.com", feedback.ContactEmail);
        Assert.Equal("personal_monthly", feedback.PlanCode);

        await using var db = await fixture.Factory.CreateDbContextAsync();
        var row = await db.UserFeedback.SingleAsync();
        Assert.Equal(feedback.Id, row.Id);
        Assert.Equal(1, row.UserProfileId);
        Assert.Equal(1, row.WorkspaceId);

        var email = Assert.Single(fixture.EmailOutbox.Requests);
        Assert.Equal(TransactionalEmailTemplate.UserFeedbackSubmitted, email.Template);
        Assert.Equal("support@example.invalid", email.RecipientEmail);
        Assert.Equal($"user_feedback_submitted:{feedback.Id}", email.CorrelationId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SubmitAsync_RejectsEmptyMessage(string message)
    {
        await using var fixture = await FeedbackFixture.CreateAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.SubmitAsync(new SubmitUserFeedbackRequestDto
        {
            Category = "bug",
            Message = message
        }));
    }

    [Fact]
    public async Task SubmitAsync_RejectsInvalidCategory()
    {
        await using var fixture = await FeedbackFixture.CreateAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.SubmitAsync(new SubmitUserFeedbackRequestDto
        {
            Category = "logs",
            Message = "Please look at this."
        }));
    }

    [Fact]
    public async Task SubmitAsync_ThrottleLimitsPerUser()
    {
        await using var fixture = await FeedbackFixture.CreateAsync(maxSubmissionsPerHour: 2);

        await fixture.Service.SubmitAsync(new SubmitUserFeedbackRequestDto { Category = "other", Message = "One" });
        await fixture.Service.SubmitAsync(new SubmitUserFeedbackRequestDto { Category = "other", Message = "Two" });

        await Assert.ThrowsAsync<FeedbackThrottledException>(() =>
            fixture.Service.SubmitAsync(new SubmitUserFeedbackRequestDto { Category = "other", Message = "Three" }));
    }

    [Fact]
    public async Task SubmitAsync_EmailOutboxFailureRollsBackFeedback()
    {
        await using var fixture = await FeedbackFixture.CreateAsync(emailOutbox: new ThrowingEmailOutbox());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.SubmitAsync(new SubmitUserFeedbackRequestDto
            {
                Category = "question_help",
                Message = "How do I export?"
            }));

        await using var db = await fixture.Factory.CreateDbContextAsync();
        Assert.Empty(await db.UserFeedback.ToListAsync());
    }

    [Fact]
    public async Task AdminMethods_FilterAndUpdateStatus()
    {
        await using var fixture = await FeedbackFixture.CreateAsync();
        var bug = await fixture.Service.SubmitAsync(new SubmitUserFeedbackRequestDto { Category = "bug", Message = "Bug" });
        await fixture.Service.SubmitAsync(new SubmitUserFeedbackRequestDto { Category = "feature_request", Message = "Idea" });

        var bugs = await fixture.Service.GetAdminListAsync(category: "bug");
        var onlyBug = Assert.Single(bugs);
        Assert.Equal(bug.Id, onlyBug.Id);

        var updated = await fixture.Service.UpdateStatusAsync(bug.Id, new UpdateUserFeedbackStatusRequestDto { Status = "reviewed" });
        Assert.Equal("reviewed", updated.Status);

        var reviewed = await fixture.Service.GetAdminListAsync(status: "reviewed");
        Assert.Equal(bug.Id, Assert.Single(reviewed).Id);
    }

    private sealed class FeedbackFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private FeedbackFixture(
            SqliteConnection connection,
            TestDbContextFactory factory,
            UserFeedbackService service,
            RecordingEmailOutbox emailOutbox)
        {
            _connection = connection;
            Factory = factory;
            Service = service;
            EmailOutbox = emailOutbox;
        }

        public TestDbContextFactory Factory { get; }
        public UserFeedbackService Service { get; }
        public RecordingEmailOutbox EmailOutbox { get; }

        public static async Task<FeedbackFixture> CreateAsync(
            int maxSubmissionsPerHour = 10,
            ITransactionalEmailOutbox? emailOutbox = null)
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<KanbanDbContext>()
                .UseSqlite(connection)
                .Options;
            var factory = new TestDbContextFactory(options);
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.EnsureCreatedAsync();
            db.UserProfiles.Add(new UserProfileEntity
            {
                Id = 1,
                Provider = "Test",
                SubjectId = "profile-1",
                DisplayName = "Profile Person",
                Email = "profile@example.com",
                BillingEmail = "billing@example.com"
            });
            db.Workspaces.Add(new WorkspaceEntity { Id = 1, Name = "Feedback Workspace", Slug = "feedback-workspace" });
            db.WorkspaceMembers.Add(new WorkspaceMemberEntity { WorkspaceId = 1, UserProfileId = 1, Role = "owner" });
            await db.SaveChangesAsync();

            var recorder = emailOutbox as RecordingEmailOutbox ?? new RecordingEmailOutbox();
            var service = new UserFeedbackService(
                factory,
                new FakeWorkspaceProvisioningService(),
                new FakeBillingGateway(),
                emailOutbox ?? recorder,
                new FixedTimeProvider(new DateTimeOffset(2026, 7, 7, 12, 0, 0, TimeSpan.Zero)),
                Options.Create(new FeedbackOptions
                {
                    SupportEmail = "support@example.invalid",
                    MaxSubmissionsPerHour = maxSubmissionsPerHour
                }),
                NullLogger<UserFeedbackService>.Instance,
                triage: new KanbanTasker.Application.Admin.AdminFeedbackTriageService(
                    new KanbanTasker.DataAccess.Repositories.Ef.EfAdminFeedbackTriageRepository(factory, new AdminActor(), TimeProvider.System),
                    new KanbanTasker.DataAccess.Repositories.Ef.EfAdminObservabilityRepository(factory, new AdminActor(), TimeProvider.System)));

            return new FeedbackFixture(connection, factory, service, recorder);
        }

        public ValueTask DisposeAsync() => _connection.DisposeAsync();
    }

    private sealed class AdminActor : KanbanTasker.DataAccess.Repositories.Contracts.IAdminAuditContext
    {
        public AdminActorDto? Current => new("fixture", "fixture", "fixture");
    }

    private sealed class TestDbContextFactory(DbContextOptions<KanbanDbContext> options) : IDbContextFactory<KanbanDbContext>
    {
        public KanbanDbContext CreateDbContext() => new(options);

        public ValueTask<KanbanDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(CreateDbContext());
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeWorkspaceProvisioningService : IWorkspaceProvisioningService
    {
        public Task<WorkspaceSession> GetOrCreateDefaultWorkspaceAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new WorkspaceSession(1, 1, "Feedback Workspace"));

        public Task<WorkspaceSession> GetDefaultWorkspaceAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new WorkspaceSession(1, 1, "Feedback Workspace"));

        public Task<int> GetOrProvisionUserProfileIdAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(1);

        public Task<WorkspaceSession> GetWorkspaceAsync(int workspaceId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new WorkspaceSession(1, workspaceId, "Feedback Workspace"));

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

    private sealed class RecordingEmailOutbox : ITransactionalEmailOutbox
    {
        public List<TransactionalEmailRequest> Requests { get; } = [];

        public Task EnqueueAsync(TransactionalEmailRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.CompletedTask;
        }

        public Task EnqueueOnceAsync(TransactionalEmailRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.CompletedTask;
        }

        public Task<bool> AddOnceAsync(
            KanbanDbContext db,
            TransactionalEmailRequest request,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(true);
        }
    }

    private sealed class ThrowingEmailOutbox : ITransactionalEmailOutbox
    {
        public Task EnqueueAsync(TransactionalEmailRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Email unavailable.");

        public Task EnqueueOnceAsync(TransactionalEmailRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Email unavailable.");

        public Task<bool> AddOnceAsync(
            KanbanDbContext db,
            TransactionalEmailRequest request,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Email unavailable.");
    }

    private sealed class FakeBillingGateway : IBillingGateway
    {
        public bool IsEnabled => true;

        public Task<BillingStatus> GetStatusAsync(string accountId, CancellationToken cancellationToken = default) =>
            GetStatusAsync(accountId, false, cancellationToken);

        public Task<BillingStatus> GetStatusAsync(string accountId, bool forceRefresh, CancellationToken cancellationToken = default) =>
            Task.FromResult(new BillingStatus("kanban_tasker", accountId, "personal_monthly", "active", null, false, "test"));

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
