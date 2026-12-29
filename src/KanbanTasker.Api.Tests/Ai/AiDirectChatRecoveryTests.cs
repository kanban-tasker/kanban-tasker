using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Api.AI;
using KanbanTasker.Api.Ai;
using KanbanTasker.Application.Ai;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Ef;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Api.Tests;

public sealed class AiDirectChatRecoveryTests
{
    [Fact]
    public async Task UnmeteredDirectChatVerifiesAccessAndReplaysWithoutMeterOrSecondProviderCall()
    {
        using var factory = new TestDbFactory();
        var session = await SeedAsync(factory);
        var gateway = new NullBillingGateway(new(true, false, 1, 1000));
        var billing = new BillingUsageGate(gateway, new NoMeter(),
            Microsoft.Extensions.Options.Options.Create(new BillingUsageOptions()),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<BillingUsageGate>.Instance);
        var model = new Model();
        var persistence = new AiAccountingPersistence(new EfAiAccountingRepository(factory));
        var service = new AiDirectChatService(new EfAiDirectChatRepository(factory), persistence,
            model, new BillingFeatureGate(gateway), billing,
            new DataProtectionAiDirectResponseProtector(new EphemeralDataProtectionProvider()),
            new AiAccountingRecoveryProcessor(persistence, billing),
            new KanbanTasker.Application.Ai.Region.AiRegionalPolicy(new SupportedAiRegion()));

        var request = new AiChatRequest([new("user", "hello")]);
        var reply = await service.SendAsync(session, request, "unmetered", default);
        Assert.Equal("reply", reply.AssistantMessage);
        Assert.Equal(reply.AssistantMessage, (await service.SendAsync(session, request, "unmetered", default)).AssistantMessage);
        Assert.Equal(1, model.Calls);
        await using var db = factory.CreateDbContext();
        Assert.Single(await db.AiDirectChatOperations.AsNoTracking().ToArrayAsync());
    }

    private sealed class NoMeter : IAiUsageEstimator
    {
        public AiUsageEstimate Estimate(AiChatRequest request) => throw new InvalidOperationException();
        public AiUsageCharge CalculateActual(AiUsageMetadata? usage, int reservedQuantity) => throw new InvalidOperationException();
        public int EstimateResponseTokens(AiChatResponse response) => throw new InvalidOperationException();
    }

    [Fact]
    public async Task Sqlite_DirectReceiptsFenceRecoveryAndExpireWithoutModelReplay()
    {
        using var factory = new TestDbFactory();
        await VerifyAsync(factory);
    }

    private static async Task VerifyAsync(IDbContextFactory<KanbanDbContext> factory)
    {
        var session = await SeedAsync(factory);
        var billing = new Billing();
        var model = new Model();
        var repository = new EfAiDirectChatRepository(factory);
        var persistence = new AiAccountingPersistence(new EfAiAccountingRepository(factory));
        var processor = new AiAccountingRecoveryProcessor(persistence, billing);
        var protection = new DataProtectionAiDirectResponseProtector(new EphemeralDataProtectionProvider());
        var service = new AiDirectChatService(
            repository,
            persistence,
            model,
            DispatchProxy.Create<IBillingFeatureGate, OpenGate>(),
            billing,
            protection,
            processor,
            new KanbanTasker.Application.Ai.Region.AiRegionalPolicy(new SupportedAiRegion()));
        var request = new AiChatRequest([new("user", "private direct message")]);

        var reply = await service.SendAsync(session, request, "success", default);
        Assert.Equal(reply.AssistantMessage, (await service.SendAsync(session, request, "success", default)).AssistantMessage);
        Assert.Equal(1, model.Calls);
        Assert.Single(billing.Commits);
        await Assert.ThrowsAsync<AiConversationConflictException>(() => service.SendAsync(session,
            request with { AllowDestructiveActions = true }, "success", default));
        await using (var db = factory.CreateDbContext())
        {
            Assert.Empty(await db.AiConversations.ToListAsync());
            var receipt = await db.AiDirectChatOperations.SingleAsync();
            Assert.DoesNotContain("reply", receipt.ProtectedResponse);
            await Assert.ThrowsAsync<System.Security.Cryptography.CryptographicException>(() => Task.Run(() =>
                protection.Unprotect(session.UserProfileId + 1, session.WorkspaceId, receipt.IdentityHash, receipt.ProtectedResponse)));
            receipt.ResponseExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1);
            await db.SaveChangesAsync();
            await AiDirectChatRetention.CleanupAsync(db, 100, default);
            db.ChangeTracker.Clear();
            Assert.Empty((await db.AiDirectChatOperations.SingleAsync()).ProtectedResponse);
        }
        Assert.Equal("result_expired", (await service.GetStatusAsync(session, "success", default)).State);
        await Assert.ThrowsAsync<AiConversationConflictException>(() => service.SendAsync(session, request, "success", default));
        Assert.Equal(1, model.Calls);

        billing.LoseReservation = true;
        await Assert.ThrowsAsync<AiConversationConflictException>(() => service.SendAsync(session, request, "lost-reservation", default));
        Assert.Equal("execution_unknown", (await service.GetStatusAsync(session, "lost-reservation", default)).State);
        Assert.Single(billing.Released);
        Assert.Equal(1, model.Calls);
        Assert.Equal(2, billing.Reservations.Count);
        await Assert.ThrowsAsync<AiConversationConflictException>(() => service.SendAsync(session, request, "lost-reservation", default));

        billing.CommitFailures = 2; // Initial commit and immediate bounded cleanup both lose the response.
        await Assert.ThrowsAsync<AiConversationConflictException>(() => service.SendAsync(session, request, "lost-commit", default));
        Assert.Equal(2, model.Calls);
        Assert.Equal(2, billing.Commits.Count);
        await using (var db = factory.CreateDbContext())
        {
            var operation = await db.AiAccountingOperations.SingleAsync(item => item.Status == "commit_pending");
            operation.NextAttemptAt = DateTimeOffset.UnixEpoch;
            await db.SaveChangesAsync();
        }
        await processor.RecoverDueAsync(default);
        Assert.Equal("completed", (await service.GetStatusAsync(session, "lost-commit", default)).State);
        Assert.Equal("reply", (await service.SendAsync(session, request, "lost-commit", default)).AssistantMessage);
        Assert.Equal(2, model.Calls);
        Assert.Equal(2, billing.Commits.Count);
        var beforeRejection = billing.ReserveCalls;
        billing.RejectReservation = true;
        var rejected = await Assert.ThrowsAsync<AiConversationConflictException>(() => service.SendAsync(session, request, "rejected", default));
        Assert.Equal("ai_request_rejected", rejected.Code);
        Assert.Equal(beforeRejection + 1, billing.ReserveCalls);
        Assert.Equal("rejected", (await service.GetStatusAsync(session, "rejected", default)).State);
        await Assert.ThrowsAsync<AiConversationConflictException>(() => service.SendAsync(session, request, "rejected", default));
        Assert.Equal(beforeRejection + 1, billing.ReserveCalls);
        Assert.Equal(2, model.Calls);
        billing.RejectReservation = false;
        await VerifyConcurrentAndStaleAsync(factory, service, session, model, request);
        await processor.RecoverDueAsync(default);
        Assert.Equal("execution_unknown", (await service.GetStatusAsync(session, "overlap", default)).State);
        model.Pending = null;
        await VerifyReceiptExpiryAsync(factory, service, session, model, request, billing);
        await VerifyWorkspaceRemovalAsync(factory, service, session, model, request, billing, processor);
    }

    private static async Task VerifyReceiptExpiryAsync(IDbContextFactory<KanbanDbContext> factory,
        AiDirectChatService service, WorkspaceSession session, Model model, AiChatRequest request, Billing billing)
    {
        await using (var db = factory.CreateDbContext())
        {
            var receipt = await db.AiDirectChatOperations.SingleAsync(item => item.IdentityHash == AiDirectChatService.IdentityHash("success"));
            receipt.CompletedAt = DateTimeOffset.UtcNow.AddDays(-31);
            await db.SaveChangesAsync();
            await AiDirectChatRetention.CleanupAsync(db, 100, default);
            Assert.False(await db.AiDirectChatOperations.AnyAsync(item => item.Id == receipt.Id));
        }
        var calls = model.Calls;
        var reservations = billing.Reservations.Count;
        await service.SendAsync(session, request, "success", default);
        Assert.Equal(calls + 1, model.Calls);
        Assert.Equal(reservations + 1, billing.Reservations.Count); // New financial key after the advertised 30-day window.
    }

    private static async Task VerifyWorkspaceRemovalAsync(IDbContextFactory<KanbanDbContext> factory,
        AiDirectChatService service, WorkspaceSession session, Model model, AiChatRequest request, Billing billing,
        AiAccountingRecoveryProcessor processor)
    {
        billing.CommitFailures = 2;
        await Assert.ThrowsAsync<AiConversationConflictException>(() => service.SendAsync(session, request, "deleted-workspace", default));
        var calls = model.Calls;
        await using (var db = factory.CreateDbContext())
        {
            var operation = await db.AiAccountingOperations.SingleAsync(item => item.Status == "commit_pending");
            operation.NextAttemptAt = DateTimeOffset.UnixEpoch;
            await db.SaveChangesAsync();
            await db.Workspaces.Where(item => item.Id == session.WorkspaceId).ExecuteDeleteAsync();
            Assert.Empty(await db.AiDirectChatOperations.ToListAsync());
            Assert.True(await db.AiAccountingOperations.AnyAsync(item => item.Id == operation.Id));
        }
        await processor.RecoverDueAsync(default);
        Assert.Equal(calls, model.Calls);
        await using var verify = factory.CreateDbContext();
        Assert.False(await verify.AiAccountingOperations.AnyAsync(item => item.Status == "commit_pending"));
    }

    private static async Task VerifyConcurrentAndStaleAsync(IDbContextFactory<KanbanDbContext> factory,
        AiDirectChatService service, WorkspaceSession session, Model model, AiChatRequest request)
    {
        var providerResponse = new TaskCompletionSource<AiChatResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        model.Pending = providerResponse.Task;
        var first = service.SendAsync(session, request, "overlap", default);
        await model.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = await Assert.ThrowsAsync<AiConversationConflictException>(() => service.SendAsync(session, request, "overlap", default));
        Assert.Equal("ai_request_in_progress", second.Code);
        await using (var db = factory.CreateDbContext())
        {
            var operation = await db.AiAccountingOperations.SingleAsync(item => item.Status == "provider_in_progress");
            operation.LockedUntil = DateTimeOffset.UtcNow.AddSeconds(-1);
            await db.SaveChangesAsync();
        }
        providerResponse.SetResult(new("late reply", [], []));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal(3, model.Calls);
        Assert.Equal("processing", (await service.GetStatusAsync(session, "overlap", default)).State);
    }

    private static async Task<WorkspaceSession> SeedAsync(IDbContextFactory<KanbanDbContext> factory)
    {
        await using var db = factory.CreateDbContext();
        var membership = new WorkspaceMemberEntity
        {
            UserProfile = new() { Provider = "test", SubjectId = Guid.NewGuid().ToString("N") },
            Workspace = new() { Name = "Direct test", Slug = Guid.NewGuid().ToString("N") }
        };
        db.WorkspaceMembers.Add(membership);
        await db.SaveChangesAsync();
        return new(membership.UserProfileId, membership.WorkspaceId, "Direct test");
    }

    public class OpenGate : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Task.CompletedTask;
    }

    private sealed class Model : IAiAssistantService
    {
        public int Calls;
        public Task<AiChatResponse>? Pending;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<AiChatResponse> ChatAsync(AiChatRequest request, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            if (Pending is null) return Task.FromResult(new AiChatResponse("reply", [], []));
            Started.TrySetResult();
            return Pending;
        }
    }

    private sealed class Billing : IDurableBillingUsageGate
    {
        public ConcurrentDictionary<string, (string Json, BillingUsageReservation Reservation)> Reservations { get; } = new();
        public ConcurrentDictionary<string, string> Commits { get; } = new();
        public ConcurrentDictionary<string, bool> Released { get; } = new();
        public bool LoseReservation;
        public int CommitFailures;
        public int ReserveCalls;
        public bool RejectReservation;

        public PreparedAiUsageReservation PrepareReservation(string accountId, AiChatRequest request, string idempotencyKey) =>
            new(1, accountId, true, "frozen", new("ai", "chat", 4, idempotencyKey, 30, 40));

        public Task<BillingUsageReservation> ReservePreparedAsync(PreparedAiUsageReservation prepared, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref ReserveCalls);
            if (RejectReservation) throw new ReservationRejected();
            var json = JsonSerializer.Serialize(prepared);
            var accepted = Reservations.GetOrAdd(prepared.Request.IdempotencyKey, _ => (json, new(
                Guid.NewGuid().ToString("N"), prepared.AccountId, "ai", "chat", 4, 30, "frozen", true)));
            Assert.Equal(accepted.Json, json);
            if (LoseReservation) { LoseReservation = false; throw new HttpRequestException("Lost reserve response."); }
            return Task.FromResult(accepted.Reservation);
        }

        public PreparedAiUsageCommit PrepareCommit(BillingUsageReservation reservation, AiChatResponse response, AiUsageCharge charge) =>
            new(1, true, new(reservation.ReservationId, "commit:" + reservation.ReservationId, charge.Credits));

        public Task<BillingUsageCommitResponse?> CommitPreparedAsync(PreparedAiUsageCommit prepared, CancellationToken cancellationToken = default)
        {
            var json = JsonSerializer.Serialize(prepared);
            Assert.Equal(Commits.GetOrAdd(prepared.Request.ReservationId, json), json);
            if (CommitFailures-- > 0) throw new HttpRequestException("Lost commit response.");
            return Task.FromResult<BillingUsageCommitResponse?>(null);
        }

        public Task ReleaseAsync(BillingUsageReservation reservation, string reason, CancellationToken cancellationToken = default)
        { Released.TryAdd(reservation.ReservationId, true); return Task.CompletedTask; }
        public AiUsageCharge CalculateCharge(BillingUsageReservation reservation, AiUsageMetadata? usage) => new(4, "frozen", false, 30, 40, null, null);
        public Task<BillingUsageReservation> ReserveAiChatAsync(string accountId, AiChatRequest request, string idempotencyKey, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
        public Task<BillingUsageCommitResponse?> CommitAsync(BillingUsageReservation reservation, AiChatResponse response, AiUsageCharge charge, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
    }

    private sealed class ReservationRejected : Exception, IBillingReservationFailure
    {
        public bool ReservationDefinitelyRejected => true;
    }
}
