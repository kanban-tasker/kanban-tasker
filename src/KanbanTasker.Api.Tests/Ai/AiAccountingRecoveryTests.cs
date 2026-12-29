using System.Collections.Concurrent;
using System.Text.Json;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Api.Ai;
using KanbanTasker.Application.Ai;
using KanbanTasker.Application.Billing;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.DataAccess.Repositories.Ef;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Api.Tests;

public sealed class AiAccountingRecoveryTests
{
    [Fact]
    public async Task Typed_transitions_reject_a_replaced_owner_without_mutating_the_operation()
    {
        const string staleToken = "v1:11111111111111111111111111111111";
        const string replacementToken = "v1:22222222222222222222222222222222";
        using var factory = new TestDbFactory();
        long id;
        await using (var db = factory.CreateDbContext())
        {
            var operation = new AiAccountingOperationEntity
            {
                ConversationId = 888, UserProfileId = 71, WorkspaceId = 42,
                Status = "provider_in_progress", AttemptToken = replacementToken,
                LockedUntil = DateTimeOffset.UtcNow.AddMinutes(2),
                ReservationRequestJson = "original-request", ReservationJson = "original-reservation"
            };
            db.AiAccountingOperations.Add(operation);
            await db.SaveChangesAsync();
            id = operation.Id;
        }
        var persistence = new AiAccountingPersistence(new EfAiAccountingRepository(factory));
        var reservation = new AiAccountingReservationWrite("changed", "reservation", "ai", "chat", 1, 1, "policy", true);
        var reply = new AiAccountingReplyWrite(71, 42, "content", "title", null,
            new AiAccountingAssistant("reply", "model", null, null, null, null, null, null,
                "reservation", Array.Empty<AiAccountingAction>()), 1, "policy", false, "changed");
        Func<Task>[] mutations =
        [
            () => persistence.RecordProviderStartingAsync(id, staleToken, reservation, default),
            () => persistence.PersistReplyAsync(id, staleToken, reply, default),
            () => persistence.RecordReleasePendingAsync(id, staleToken, "changed", default),
            () => persistence.CompleteCommitAsync(id, staleToken, 1, "usage", default),
            () => persistence.CompleteReleaseAsync(id, staleToken, default),
            () => persistence.RejectReservationAsync(id, staleToken, default)
        ];
        foreach (var mutation in mutations)
        {
            var conflict = await Assert.ThrowsAsync<AiConversationConflictException>(mutation);
            Assert.Equal("ai_request_in_progress", conflict.Code);
        }
        await using var verify = factory.CreateDbContext();
        var unchanged = await verify.AiAccountingOperations.SingleAsync(item => item.Id == id);
        Assert.Equal(replacementToken, unchanged.AttemptToken);
        Assert.Equal("provider_in_progress", unchanged.Status);
        Assert.Equal("original-request", unchanged.ReservationRequestJson);
        Assert.Equal("original-reservation", unchanged.ReservationJson);
        Assert.Empty(unchanged.CommitRequestJson);
        Assert.Null(unchanged.CompletedAt);
    }

    [Fact]
    public async Task Sqlite_ReconcilesInterruptedAccountingWithoutConversationOrProvider()
    {
        using var factory = new TestDbFactory();
        await VerifyAsync(factory);
    }

    private static async Task VerifyAsync(IDbContextFactory<KanbanDbContext> factory)
    {
        var billing = new AccountingProvider();
        var persistence = new AiAccountingPersistence(new EfAiAccountingRepository(factory));
        var first = new AiAccountingRecoveryProcessor(persistence, billing);
        var replacement = new AiAccountingRecoveryProcessor(persistence, billing);
        var reservation = new PreparedAiUsageReservation(1, "71", true, "frozen-policy",
            new("ai", "chat", 7, "accepted-before-process-loss", 123, 456,
                new Dictionary<string, object?> { ["workspace_id"] = "42" }));
        // The provider accepted the request; its response never reached the old process.
        var accepted = await billing.ReservePreparedAsync(reservation);
        var lostReserve = await SeedAsync(factory, 101, "reservation_pending", reservation, null, null);
        var winners = await Task.WhenAll(first.TryRecoverAsync(lostReserve, default), replacement.TryRecoverAsync(lostReserve, default));
        Assert.Single(winners, value => value);
        Assert.Single(billing.Reservations);
        Assert.Equal(2, billing.ReserveCalls);
        Assert.Single(billing.Released);
        await AssertStateAsync(factory, lostReserve, "released");
        Assert.False(await replacement.TryRecoverAsync(lostReserve, default));

        var executed = await SeedAsync(factory, 102, "provider_in_progress", reservation, accepted, null);
        await first.RecoverDueAsync(default);
        await AssertStateAsync(factory, executed, "released");
        Assert.Equal(2, billing.ReserveCalls);

        var commitReservation = reservation with { Request = reservation.Request with { IdempotencyKey = "paid-reply" } };
        var commitAccepted = await billing.ReservePreparedAsync(commitReservation);
        var commit = new PreparedAiUsageCommit(1, true, new(commitAccepted.ReservationId,
            "stable-commit", 4, Model: "frozen-model", Metadata: new Dictionary<string, object?> { ["tool_result_count"] = 2 }));
        var lostCommit = await SeedAsync(factory, 103, "commit_pending", commitReservation, commitAccepted, commit);
        billing.LoseNextCommitResponse = true;
        Assert.False(await first.TryRecoverAsync(lostCommit, default));
        Assert.Single(billing.Commits);
        await AssertStateAsync(factory, lostCommit, "commit_pending");
        // A restart cannot bypass the persisted cooldown.
        Assert.False(await replacement.TryRecoverAsync(lostCommit, default));
        await using (var db = factory.CreateDbContext())
        {
            await db.AiAccountingOperations.Where(item => item.Id == lostCommit).ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.NextAttemptAt, DateTimeOffset.UnixEpoch));
        }
        Assert.True(await replacement.TryRecoverAsync(lostCommit, default));
        Assert.Single(billing.Commits);
        Assert.Equal(2, billing.CommitCalls);
        await AssertStateAsync(factory, lostCommit, "completed");

        var corrupt = await SeedAsync(factory, 104, "commit_pending", reservation, accepted with { AccountId = "another-account" }, commit);
        Assert.False(await first.TryRecoverAsync(corrupt, default));
        Assert.Equal(2, billing.CommitCalls);
        await AssertStateAsync(factory, corrupt, "commit_pending");
        await VerifyLegacyAsync(factory, first);
        var rejected = await SeedAsync(factory, 105, "reservation_pending", reservation with
        {
            Request = reservation.Request with { IdempotencyKey = "never-accepted" }
        }, null, null);
        billing.RejectReservation = true;
        var beforeRejection = billing.ReserveCalls;
        Assert.True(await first.TryRecoverAsync(rejected, default));
        await AssertStateAsync(factory, rejected, "released");
        Assert.False(await replacement.TryRecoverAsync(rejected, default));
        Assert.Equal(beforeRejection + 1, billing.ReserveCalls);
    }

    private static async Task VerifyLegacyAsync(IDbContextFactory<KanbanDbContext> factory, AiAccountingRecoveryProcessor processor)
    {
        long knownId;
        long unknownId;
        long missingReplyId;
        long corruptReplyId;
        long terminalId;
        await using (var db = factory.CreateDbContext())
        {
            var conversation = new AiConversationEntity
            {
                Title = "Legacy recovery",
                Workspace = new WorkspaceEntity { Name = "Legacy", Slug = "legacy-ai" },
                UserProfile = new UserProfileEntity { Provider = "test", SubjectId = Guid.NewGuid().ToString("N") }
            };
            db.AiConversations.Add(conversation);
            await db.SaveChangesAsync();
            var known = new AiConversationExchangeEntity
            {
                ConversationId = conversation.Id, ClientMessageId = "legacy-known", RequestHash = "legacy-hash",
                BillingReservationId = "legacy-reservation", BillingEnabled = true,
                UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-10)
            };
            var unknown = new AiConversationExchangeEntity
            {
                ConversationId = conversation.Id, ClientMessageId = "legacy-unknown", RequestHash = "legacy-hash-2",
                UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-10)
            };
            var missingReply = new AiConversationExchangeEntity
            {
                ConversationId = conversation.Id, ClientMessageId = "legacy-missing-reply", RequestHash = "legacy-hash-3",
                Status = "commit_pending", BillingReservationId = "legacy-missing-reservation", BillingEnabled = true,
                UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-10)
            };
            var invalidMessage = new AiConversationMessageEntity
            {
                ConversationId = conversation.Id, Role = "assistant", Content = "Persisted result",
                Actions = [new AiConversationActionEntity { Name = "fixture", ArgumentsJson = "{invalid" }]
            };
            db.AiConversationMessages.Add(invalidMessage);
            await db.SaveChangesAsync();
            var corruptReply = new AiConversationExchangeEntity
            {
                ConversationId = conversation.Id, ClientMessageId = "legacy-corrupt-reply", RequestHash = "legacy-hash-4",
                Status = "response_persisted", AssistantMessageId = invalidMessage.Id,
                BillingReservationId = "legacy-corrupt-reservation", BillingEnabled = true,
                UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-10)
            };
            var terminal = new AiConversationExchangeEntity
            {
                ConversationId = conversation.Id, ClientMessageId = "legacy-failed", RequestHash = "legacy-hash-5",
                Status = "failed", BillingReservationId = "already-released", BillingEnabled = true,
                UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-10)
            };
            db.AiConversationExchanges.AddRange(missingReply, corruptReply, known, unknown, terminal);
            await db.SaveChangesAsync();
            knownId = known.Id;
            unknownId = unknown.Id;
            missingReplyId = missingReply.Id;
            corruptReplyId = corruptReply.Id;
            terminalId = terminal.Id;
        }
        await processor.RecoverDueAsync(default);
        await using var verify = factory.CreateDbContext();
        Assert.Equal("released", (await verify.AiAccountingOperations.SingleAsync(item => item.ExchangeId == knownId)).Status);
        Assert.Equal("reconciliation_required", (await verify.AiAccountingOperations.SingleAsync(item => item.ExchangeId == unknownId)).Status);
        var missing = await verify.AiAccountingOperations.SingleAsync(item => item.ExchangeId == missingReplyId);
        Assert.Equal("reconciliation_required", missing.Status);
        Assert.Equal("legacy_ai_response_unavailable", missing.FailureCode);
        var corrupt = await verify.AiAccountingOperations.SingleAsync(item => item.ExchangeId == corruptReplyId);
        Assert.Equal("reconciliation_required", corrupt.Status);
        Assert.Equal("legacy_ai_response_invalid", corrupt.FailureCode);
        Assert.False(await verify.AiAccountingOperations.AnyAsync(item => item.ExchangeId == terminalId));
    }

    private static async Task<long> SeedAsync(IDbContextFactory<KanbanDbContext> factory, long exchangeId,
        string status, PreparedAiUsageReservation reserve, BillingUsageReservation? reservation, PreparedAiUsageCommit? commit)
    {
        await using var db = factory.CreateDbContext();
        var now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, default));
        var operation = new AiAccountingOperationEntity
        {
            // No conversation or account row survives. Recovery is deliberately independent of their cascade.
            ExchangeId = exchangeId, ConversationId = 888, UserProfileId = 71, WorkspaceId = 42,
            CreatedAt = now, UpdatedAt = now, Status = status,
            ReservationRequestJson = JsonSerializer.Serialize(reserve),
            ReservationJson = reservation is null ? "" : JsonSerializer.Serialize(reservation),
            CommitRequestJson = commit is null ? "" : JsonSerializer.Serialize(commit)
        };
        db.AiAccountingOperations.Add(operation);
        await db.SaveChangesAsync();
        return operation.Id;
    }

    private static async Task AssertStateAsync(IDbContextFactory<KanbanDbContext> factory, long id, string expected)
    {
        await using var db = factory.CreateDbContext();
        var operation = await db.AiAccountingOperations.SingleAsync(item => item.Id == id);
        Assert.Equal(expected, operation.Status);
        Assert.Empty(operation.AttemptToken);
        Assert.Null(operation.LockedUntil);
        if (expected is "released" or "completed")
        {
            Assert.NotNull(operation.CompletedAt);
            Assert.Empty(operation.ReservationRequestJson);
            Assert.Empty(operation.ReservationJson);
            Assert.Empty(operation.CommitRequestJson);
            Assert.Equal(0, operation.RecoveryAttempts);
        }
    }

    private sealed class AccountingProvider : IDurableBillingUsageGate
    {
        public ConcurrentDictionary<string, BillingUsageReservation> Reservations { get; } = new();
        public ConcurrentDictionary<string, string> Released { get; } = new();
        public ConcurrentDictionary<string, PreparedAiUsageCommit> Commits { get; } = new();
        public int ReserveCalls;
        public int CommitCalls;
        public bool LoseNextCommitResponse { get; set; }
        public bool RejectReservation { get; set; }

        public Task<BillingUsageReservation> ReservePreparedAsync(PreparedAiUsageReservation prepared, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref ReserveCalls);
            if (RejectReservation) throw new ReservationRejected();
            return Task.FromResult(Reservations.GetOrAdd(prepared.Request.IdempotencyKey, _ => new(
                Guid.NewGuid().ToString("N"), prepared.AccountId, prepared.Request.MeterCode, prepared.Request.FeatureKey,
                prepared.Request.Quantity, prepared.Request.EstimatedInputTokens ?? 0, prepared.PricingPolicyVersion, prepared.IsEnabled)));
        }

        public Task<BillingUsageCommitResponse?> CommitPreparedAsync(PreparedAiUsageCommit prepared, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref CommitCalls);
            var committed = Commits.GetOrAdd(prepared.Request.ReservationId, prepared);
            Assert.Equal(JsonSerializer.Serialize(committed), JsonSerializer.Serialize(prepared));
            if (LoseNextCommitResponse)
            {
                LoseNextCommitResponse = false;
                throw new HttpRequestException("Test response lost after provider acceptance.");
            }
            return Task.FromResult<BillingUsageCommitResponse?>(new("usage", prepared.Request.ReservationId, prepared.Request.ActualQuantity!.Value, 20));
        }

        public Task ReleaseAsync(BillingUsageReservation reservation, string reason, CancellationToken cancellationToken = default)
        {
            Released.TryAdd(reservation.ReservationId, reason);
            return Task.CompletedTask;
        }

        public PreparedAiUsageReservation PrepareReservation(string accountId, AiChatRequest request, string idempotencyKey) => throw new InvalidOperationException("Recovery must not re-estimate.");
        public PreparedAiUsageCommit PrepareCommit(BillingUsageReservation reservation, AiChatResponse response, AiUsageCharge charge) => throw new InvalidOperationException("Recovery must not recalculate.");
        public AiUsageCharge CalculateCharge(BillingUsageReservation reservation, AiUsageMetadata? usage) => throw new InvalidOperationException("Recovery must not recalculate.");
        public Task<BillingUsageReservation> ReserveAiChatAsync(string accountId, AiChatRequest request, string idempotencyKey, CancellationToken cancellationToken = default) => throw new InvalidOperationException("Use frozen requests.");
        public Task<BillingUsageCommitResponse?> CommitAsync(BillingUsageReservation reservation, AiChatResponse response, AiUsageCharge charge, CancellationToken cancellationToken = default) => throw new InvalidOperationException("Use frozen requests.");
    }

    private sealed class ReservationRejected : Exception, IBillingReservationFailure
    {
        public bool ReservationDefinitelyRejected => true;
    }
}
