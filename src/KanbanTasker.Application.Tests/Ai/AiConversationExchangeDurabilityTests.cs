using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Ai;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Shared.Dto;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace KanbanTasker.Application.Tests.Ai;

public sealed class AiConversationExchangeDurabilityTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"ai-exchanges-{Guid.NewGuid():N}.db");

    [Fact]
    public async Task Definite_reservation_rejection_is_terminal_without_retry_or_provider_execution()
    {
        var fixture = await CreateFixtureAsync();
        fixture.Billing.RejectReservation = true;
        var request = new SendAiConversationMessageRequestDto { Content = "rejected", ClientMessageId = "rejected" };
        await Assert.ThrowsAsync<ReservationRejected>(() => fixture.Service.SendMessageAsync(fixture.Session, fixture.ConversationId, request));
        var replay = await Assert.ThrowsAsync<AiConversationConflictException>(() => fixture.Service.SendMessageAsync(fixture.Session, fixture.ConversationId, request));
        Assert.Equal("ai_request_rejected", replay.Code);
        Assert.Single(fixture.Billing.PreparedRequests);
        Assert.Equal(0, fixture.Assistant.CallCount);
        Assert.Equal(0, fixture.Billing.ReleaseCount);
        Assert.Equal(0, fixture.Billing.CommitCount);
        await using var db = fixture.Factory.CreateDbContext();
        var operation = await db.AiAccountingOperations.SingleAsync();
        Assert.Equal("released", operation.Status);
        Assert.Equal("ai_reservation_rejected", operation.FailureCode);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Expired_accounting_metadata_does_not_allow_reexecution_or_recreate_recovery(bool failProvider, bool concurrentReplay)
    {
        var fixture = await CreateFixtureAsync(failProvider: failProvider);
        var request = new SendAiConversationMessageRequestDto { Content = "retained exchange", ClientMessageId = "retention-replay" };
        if (failProvider)
            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.SendMessageAsync(fixture.Session, fixture.ConversationId, request));
        else
            await fixture.Service.SendMessageAsync(fixture.Session, fixture.ConversationId, request);

        await using (var db = fixture.Factory.CreateDbContext())
        {
            var operation = await db.AiAccountingOperations.SingleAsync();
            Assert.Empty(operation.ReservationRequestJson);
            Assert.Empty(operation.ReservationJson);
            Assert.Empty(operation.CommitRequestJson);
            Assert.NotNull(operation.PayloadsClearedAt);
            operation.CompletedAt = DateTimeOffset.UtcNow.AddDays(-31);
            await db.SaveChangesAsync();
        }

        async Task ReplayAsync()
        {
            if (failProvider)
            {
                var conflict = await Assert.ThrowsAsync<AiConversationConflictException>(() =>
                    fixture.Service.SendMessageAsync(fixture.Session, fixture.ConversationId, request));
                Assert.Equal("ai_execution_unknown", conflict.Code);
            }
            else
                Assert.Equal("assistant reply", (await fixture.Service.SendMessageAsync(fixture.Session, fixture.ConversationId, request)).AssistantMessage.Content);
        }

        async Task CleanupAsync()
        {
            await using var db = fixture.Factory.CreateDbContext();
            Assert.Equal(1, await KanbanTasker.DataAccess.Queries.AiAccountingRetention.CleanupAsync(db, 100, default));
        }

        if (concurrentReplay)
        {
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cleanup = Task.Run(async () => { await start.Task; await CleanupAsync(); });
            var replay = Task.Run(async () => { await start.Task; await ReplayAsync(); });
            start.SetResult();
            await Task.WhenAll(cleanup, replay);
        }
        else
            await CleanupAsync();

        await ReplayAsync();

        var status = await fixture.Service.GetExchangeStatusAsync(fixture.Session, fixture.ConversationId, request.ClientMessageId!);
        Assert.Equal(failProvider ? "execution_unknown" : "completed", status.State);
        Assert.Null(status.RetryAfterSeconds);
        Assert.Equal(1, fixture.Assistant.CallCount);
        Assert.Equal(1, fixture.Billing.ReserveCount);
        Assert.Equal(failProvider ? 0 : 1, fixture.Billing.CommitCount);
        Assert.Equal(failProvider ? 1 : 0, fixture.Billing.ReleaseCount);
        await using var verify = fixture.Factory.CreateDbContext();
        Assert.Empty(await verify.AiAccountingOperations.ToListAsync());
    }

    [Fact]
    public async Task Request_identity_encoding_cannot_alias_context_boundaries()
    {
        var fixture = await CreateFixtureAsync();
        await fixture.Service.SendMessageAsync(fixture.Session, fixture.ConversationId,
            new() { Content = "hello", ClientMessageId = "delimiter", ContextMessages = [new() { Role = "user", Content = "extra" }] });
        var exception = await Assert.ThrowsAsync<AiConversationConflictException>(() => fixture.Service.SendMessageAsync(
            fixture.Session, fixture.ConversationId, new() { Content = "hello\nuser\0extra", ClientMessageId = "delimiter" }));
        Assert.Equal("ai_request_conflict", exception.Code);
        Assert.Equal(1, fixture.Assistant.CallCount);
    }

    [Fact]
    public async Task Ordinary_legacy_hash_replay_keeps_existing_result_without_new_execution()
    {
        var fixture = await CreateFixtureAsync();
        var request = new SendAiConversationMessageRequestDto { Content = "legacy replay", ClientMessageId = "legacy-hash" };
        var original = await fixture.Service.SendMessageAsync(fixture.Session, fixture.ConversationId, request);
        await using (var db = fixture.Factory.CreateDbContext())
        {
            var exchange = await db.AiConversationExchanges.SingleAsync();
            exchange.RequestHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes("\nlegacy replay")));
            await db.SaveChangesAsync();
        }
        var replay = await fixture.Service.SendMessageAsync(fixture.Session, fixture.ConversationId, request);
        Assert.Equal(original.AssistantMessage.Id, replay.AssistantMessage.Id);
        Assert.Equal(1, fixture.Assistant.CallCount);
    }

    [Fact]
    public async Task Lost_reservation_response_reuses_frozen_request_and_never_starts_provider()
    {
        var fixture = await CreateFixtureAsync();
        fixture.Billing.LoseFirstReservationResponse = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => fixture.Service.SendMessageAsync(fixture.Session,
            fixture.ConversationId, new() { Content = "reserve loss", ClientMessageId = "reserve-loss" }));
        Assert.Equal(0, fixture.Assistant.CallCount);
        Assert.Equal(2, fixture.Billing.ReserveCount);
        Assert.Equal(1, fixture.Billing.ReleaseCount);
        Assert.Equal(fixture.Billing.PreparedRequests[0], fixture.Billing.PreparedRequests[1]);
        await using var db = fixture.Factory.CreateDbContext();
        Assert.Equal("released", (await db.AiAccountingOperations.SingleAsync()).Status);
    }

    [Fact]
    public async Task Commit_cooldown_survives_client_retry_without_repeating_provider_or_messages()
    {
        var fixture = await CreateFixtureAsync();
        fixture.Billing.CommitFailuresRemaining = 2;
        var request = new SendAiConversationMessageRequestDto { Content = "commit retry", ClientMessageId = "commit-cooldown" };
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.SendMessageAsync(fixture.Session, fixture.ConversationId, request));
        await Assert.ThrowsAsync<AiConversationConflictException>(() => fixture.Service.SendMessageAsync(fixture.Session, fixture.ConversationId, request));
        Assert.Equal(2, fixture.Billing.CommitCount);
        await using (var db = fixture.Factory.CreateDbContext())
        {
            await db.AiAccountingOperations.ExecuteUpdateAsync(setters => setters.SetProperty(item => item.NextAttemptAt, DateTimeOffset.UnixEpoch));
        }
        var result = await fixture.Service.SendMessageAsync(fixture.Session, fixture.ConversationId, request);
        Assert.Equal(2, result.Conversation.Messages.Count);
        Assert.Equal(1, fixture.Assistant.CallCount);
        Assert.Equal(1, fixture.Billing.ReserveCount);
        Assert.Equal(3, fixture.Billing.CommitCount);
        Assert.Equal(0, fixture.Billing.ReleaseCount);
    }

    [Fact]
    public async Task Expired_provider_attempt_cannot_persist_a_late_reply_or_execute_again()
    {
        var fixture = await CreateFixtureAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Assistant.BeforeReplyAsync = () => { started.TrySetResult(); return release.Task; };
        var request = new SendAiConversationMessageRequestDto { Content = "slow", ClientMessageId = "late-reply" };
        var sending = fixture.Service.SendMessageAsync(fixture.Session, fixture.ConversationId, request);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.ThrowsAsync<AiConversationConflictException>(() => fixture.Service.SendMessageAsync(
            fixture.Session, fixture.ConversationId, request));
        await using (var db = fixture.Factory.CreateDbContext())
        {
            await db.AiAccountingOperations.ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.LockedUntil, DateTimeOffset.UtcNow.AddMinutes(-1)));
        }
        await new AiAccountingRecoveryProcessor(
            new KanbanTasker.Api.Ai.AiAccountingPersistence(
                new KanbanTasker.DataAccess.Repositories.Ef.EfAiAccountingRepository(fixture.Factory)),
            fixture.Billing).RecoverDueAsync(default);
        release.SetResult();
        await Assert.ThrowsAsync<AiConversationConflictException>(() => sending);
        var status = await fixture.Service.GetExchangeStatusAsync(fixture.Session, fixture.ConversationId, request.ClientMessageId!);
        Assert.Equal("execution_unknown", status.State);
        Assert.Null(status.RetryAfterSeconds);
        await Assert.ThrowsAsync<AiConversationConflictException>(() => fixture.Service.SendMessageAsync(
            fixture.Session, fixture.ConversationId, request));
        Assert.Equal(1, fixture.Assistant.CallCount);
        Assert.Equal(1, fixture.Billing.ReleaseCount);
        Assert.Equal(0, fixture.Billing.CommitCount);
        await using var verify = fixture.Factory.CreateDbContext();
        Assert.Empty(await verify.AiConversationMessages.ToListAsync());
    }

    [Fact]
    public async Task Conversation_deleted_during_execution_keeps_accounting_and_releases_without_persisting_reply()
    {
        var fixture = await CreateFixtureAsync();
        fixture.Assistant.BeforeReplyAsync = () => fixture.Service.DeleteAsync(fixture.Session, fixture.ConversationId);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => fixture.Service.SendMessageAsync(
            fixture.Session, fixture.ConversationId, new() { Content = "delete", ClientMessageId = "deleted" }));
        Assert.Equal(1, fixture.Billing.ReleaseCount);
        Assert.Equal(0, fixture.Billing.CommitCount);
        await using var db = fixture.Factory.CreateDbContext();
        Assert.Empty(await db.AiConversations.ToListAsync());
        Assert.Empty(await db.AiConversationExchanges.ToListAsync());
        Assert.Equal("released", (await db.AiAccountingOperations.SingleAsync()).Status);
    }

    [Fact]
    public async Task Incremental_send_and_exact_recovery_do_not_return_all_history_or_expose_another_owner()
    {
        var fixture = await CreateFixtureAsync();
        await using (var db = fixture.Factory.CreateDbContext())
        {
            db.AiConversationMessages.AddRange(Enumerable.Range(0, 180).Select(index => new AiConversationMessageEntity
            {
                ConversationId = fixture.ConversationId,
                Role = index % 2 == 0 ? "user" : "assistant",
                Content = "Historical message " + index,
                CreatedAt = DateTimeOffset.UtcNow.AddDays(-1).AddMinutes(index)
            }));
            await db.SaveChangesAsync();
        }

        var request = new SendAiConversationMessageRequestDto { Content = "incremental", ClientMessageId = "bounded-send" };
        var result = await fixture.Service.SendIncrementalAsync(fixture.Session, fixture.ConversationId, request);
        Assert.IsType<AiConversationSummaryDto>(result.Conversation);
        Assert.Equal("incremental", result.UserMessage.Content);
        var status = await fixture.Service.GetExchangeStatusAsync(fixture.Session, fixture.ConversationId, "bounded-send");
        Assert.Equal("completed", status.State);
        Assert.Null(status.RetryAfterSeconds);
        Assert.Equal(result.AssistantMessage.Id, status.Result!.AssistantMessage.Id);
        Assert.Equal(1, fixture.Assistant.CallCount);

        await Assert.ThrowsAsync<KeyNotFoundException>(() => fixture.Service.GetExchangeStatusAsync(
            new WorkspaceSession(8, 42, "Scoped"), fixture.ConversationId, "bounded-send"));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => fixture.Service.GetExchangeStatusAsync(
            fixture.Session, fixture.ConversationId, "missing"));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.SendIncrementalAsync(
            fixture.Session, fixture.ConversationId, new() { Content = "missing identity" }));
        Assert.Equal(1, fixture.Assistant.CallCount);

        // The old contract must still supply complete history to installed clients.
        var legacy = await fixture.Service.SendMessageAsync(fixture.Session, fixture.ConversationId,
            new() { Content = "legacy", ClientMessageId = "legacy-send" });
        Assert.Equal(184, legacy.Conversation.Messages.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OperatorFundedKoraSharesUnmeteredResultsAcrossBothMessageRoutes(bool incrementalFirst)
    {
        var fixture = await CreateFixtureAsync(operatorAi: true);
        var request = new SendAiConversationMessageRequestDto { Content = "hello", ClientMessageId = "operator-1" };
        if (incrementalFirst) await fixture.Service.SendIncrementalAsync(fixture.Session, fixture.ConversationId, request);
        var full = await fixture.Service.SendMessageAsync(fixture.Session, fixture.ConversationId, request);
        var incremental = await fixture.Service.SendIncrementalAsync(fixture.Session, fixture.ConversationId, request);
        Assert.Equal(full.AssistantMessage.Id, incremental.AssistantMessage.Id);
        Assert.Equal("assistant reply", full.AssistantMessage.Content);
        Assert.Null(full.AssistantMessage.ChargedCredits);
        await using var db = fixture.Factory.CreateDbContext();
        var exchange = Assert.Single(await db.AiConversationExchanges.AsNoTracking().ToArrayAsync());
        Assert.False(exchange.BillingEnabled);
        Assert.Equal(0, exchange.EstimatedQuantity);
        Assert.Equal(1, fixture.Assistant.CallCount);
    }

    [Fact]
    public async Task DisabledKoraDeniesWorkBeforeProviderOrAccounting()
    {
        var fixture = await CreateFixtureAsync(operatorAi: false);
        var request = new SendAiConversationMessageRequestDto { Content = "hello", ClientMessageId = "disabled-1" };
        var error = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            fixture.Service.SendIncrementalAsync(fixture.Session, fixture.ConversationId, request));
        Assert.DoesNotContain("plan", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, fixture.Assistant.CallCount);
        await using var db = fixture.Factory.CreateDbContext();
        Assert.Empty(await db.AiAccountingOperations.AsNoTracking().ToArrayAsync());
    }

    private sealed class NoMeter : IAiUsageEstimator
    {
        public AiUsageEstimate Estimate(AiChatRequest request) => throw new InvalidOperationException();
        public AiUsageCharge CalculateActual(AiUsageMetadata? usage, int reservedQuantity) => throw new InvalidOperationException();
        public int EstimateResponseTokens(AiChatResponse response) => throw new InvalidOperationException();
    }

    [Fact]
    public async Task Completed_retry_replays_messages_without_provider_or_billing_duplication()
    {
        var fixture = await CreateFixtureAsync();
        var request = new SendAiConversationMessageRequestDto { Content = "hello", ClientMessageId = "request-1" };

        var first = await fixture.Service.SendMessageAsync(fixture.Session, fixture.ConversationId, request);
        var replay = await fixture.Service.SendMessageAsync(fixture.Session, fixture.ConversationId, request);

        Assert.Equal(first.UserMessage.Id, replay.UserMessage.Id);
        Assert.Equal(first.AssistantMessage.Id, replay.AssistantMessage.Id);
        Assert.Equal(1, fixture.Assistant.CallCount);
        Assert.Equal(1, fixture.Billing.ReserveCount);
        Assert.Equal(1, fixture.Billing.CommitCount);
        Assert.Equal(3, first.AssistantMessage.ChargedCredits);
        Assert.Equal("test-policy", first.AssistantMessage.PricingPolicyVersion);
    }

    [Fact]
    public async Task Commit_failure_retries_commit_without_another_provider_request_or_reservation()
    {
        var fixture = await CreateFixtureAsync(failFirstCommit: true);
        var request = new SendAiConversationMessageRequestDto { Content = "hello", ClientMessageId = "request-2" };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Service.SendMessageAsync(fixture.Session, fixture.ConversationId, request));
        var replay = await fixture.Service.SendMessageAsync(fixture.Session, fixture.ConversationId, request);

        Assert.Equal("assistant reply", replay.AssistantMessage.Content);
        Assert.Equal(1, fixture.Assistant.CallCount);
        Assert.Equal(1, fixture.Billing.ReserveCount);
        Assert.Equal(2, fixture.Billing.CommitCount);
        Assert.Equal(3, replay.AssistantMessage.ChargedCredits);
        Assert.Equal(0, fixture.Billing.ReleaseCount);
    }

    [Fact]
    public async Task Provider_failure_releases_the_full_reservation_once()
    {
        var fixture = await CreateFixtureAsync(failProvider: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Service.SendMessageAsync(
                fixture.Session,
                fixture.ConversationId,
                new SendAiConversationMessageRequestDto { Content = "hello", ClientMessageId = "provider-failure" }));

        Assert.Equal(1, fixture.Assistant.CallCount);
        Assert.Equal(1, fixture.Billing.ReserveCount);
        Assert.Equal(0, fixture.Billing.CommitCount);
        Assert.Equal(1, fixture.Billing.ReleaseCount);
    }

    [Fact]
    public async Task Reused_request_id_with_different_content_is_rejected()
    {
        var fixture = await CreateFixtureAsync();
        await fixture.Service.SendMessageAsync(
            fixture.Session,
            fixture.ConversationId,
            new SendAiConversationMessageRequestDto { Content = "first", ClientMessageId = "same" });

        var conflict = await Assert.ThrowsAsync<AiConversationConflictException>(() =>
            fixture.Service.SendMessageAsync(
                fixture.Session,
                fixture.ConversationId,
                new SendAiConversationMessageRequestDto { Content = "different", ClientMessageId = "same" }));

        Assert.Equal("ai_request_conflict", conflict.Code);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(_databasePath))
        {
            File.Delete(_databasePath);
        }
    }

    private async Task<Fixture> CreateFixtureAsync(bool failFirstCommit = false, bool failProvider = false, bool? operatorAi = null)
    {
        var options = new DbContextOptionsBuilder<KanbanDbContext>()
            .UseSqlite($"Data Source={_databasePath}")
            .Options;
        var factory = new TestDbContextFactory(options);
        long conversationId;
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            db.UserProfiles.Add(new UserProfileEntity { Id = 7, SubjectId = "user-7", DisplayName = "User" });
            db.Workspaces.Add(new WorkspaceEntity { Id = 42, Name = "Scoped", Slug = "scoped" });
            var conversation = new AiConversationEntity
            {
                WorkspaceId = 42,
                UserProfileId = 7,
                Title = "Conversation"
            };
            db.AiConversations.Add(conversation);
            await db.SaveChangesAsync();
            conversationId = conversation.Id;
        }

        var assistant = new RecordingAssistantService(failProvider);
        var billing = new RecordingUsageGate(failFirstCommit);
        var gateway = new NullBillingGateway(new(operatorAi ?? false, true, 1, 1000));
        var service = new AiConversationService(
            factory,
            new KanbanTasker.Api.Ai.AiAccountingPersistence(
                new KanbanTasker.DataAccess.Repositories.Ef.EfAiAccountingRepository(factory)),
            assistant,
            new UnusedToolExecutor(),
            operatorAi is null ? new AllowAllFeatureGate() : new BillingFeatureGate(gateway),
            operatorAi is null ? billing : new BillingUsageGate(gateway, new NoMeter(),
                Microsoft.Extensions.Options.Options.Create(new BillingUsageOptions()),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<BillingUsageGate>.Instance),
            new KanbanTasker.Application.Ai.Region.AiRegionalPolicy(new SupportedAiRegion()));
        return new Fixture(service, assistant, billing, new WorkspaceSession(7, 42, "Scoped"), conversationId, factory);
    }

    private sealed record Fixture(
        AiConversationService Service,
        RecordingAssistantService Assistant,
        RecordingUsageGate Billing,
        WorkspaceSession Session,
        long ConversationId,
        TestDbContextFactory Factory);

    private sealed class TestDbContextFactory(DbContextOptions<KanbanDbContext> options) : IDbContextFactory<KanbanDbContext>
    {
        public KanbanDbContext CreateDbContext() => new(options);
    }

    private sealed class RecordingAssistantService(bool failProvider) : IAiAssistantService
    {
        public Func<Task>? BeforeReplyAsync { get; set; }
        public int CallCount { get; private set; }
        public async Task<AiChatResponse> ChatAsync(AiChatRequest request, CancellationToken cancellationToken = default)
        {
            CallCount++;
            if (BeforeReplyAsync is not null) await BeforeReplyAsync();
            if (failProvider)
            {
                throw new InvalidOperationException("Provider unavailable.");
            }

            return new AiChatResponse(
                "assistant reply",
                [],
                [],
                new AiUsageMetadata(10, 5, 15, "test-model"));
        }
    }

    private sealed class RecordingUsageGate(bool failFirstCommit) : IDurableBillingUsageGate
    {
        public bool RejectReservation { get; set; }
        public bool LoseFirstReservationResponse { get; set; }
        public int CommitFailuresRemaining { get; set; } = failFirstCommit ? 1 : 0;
        public List<string> PreparedRequests { get; } = [];
        public PreparedAiUsageReservation PrepareReservation(string accountId, AiChatRequest request, string idempotencyKey) =>
            new(1, accountId, true, "test-policy", new("ai", "chat", 3, idempotencyKey, 10));
        public async Task<BillingUsageReservation> ReservePreparedAsync(PreparedAiUsageReservation prepared, CancellationToken cancellationToken = default)
        {
            PreparedRequests.Add(System.Text.Json.JsonSerializer.Serialize(prepared));
            if (RejectReservation) throw new ReservationRejected();
            var result = await ReserveAiChatAsync(prepared.AccountId, new([], "42"), prepared.Request.IdempotencyKey, cancellationToken);
            if (LoseFirstReservationResponse && ReserveCount == 1) throw new HttpRequestException("Lost accepted reservation response.");
            return result;
        }
        public PreparedAiUsageCommit PrepareCommit(BillingUsageReservation reservation, AiChatResponse response, AiUsageCharge charge) =>
            new(1, true, new(reservation.ReservationId, "commit:" + reservation.ReservationId, charge.Credits));
        public Task<BillingUsageCommitResponse?> CommitPreparedAsync(PreparedAiUsageCommit prepared, CancellationToken cancellationToken = default) =>
            CommitAsync(new(prepared.Request.ReservationId, "7", "ai", "chat", 3, 10, "test-policy", true),
                new("reply", [], []), new(prepared.Request.ActualQuantity!.Value, "test-policy", false, 10, 0, 0, 5), cancellationToken);
        public int ReserveCount { get; private set; }
        public int CommitCount { get; private set; }
        public int ReleaseCount { get; private set; }

        public Task<BillingUsageReservation> ReserveAiChatAsync(string accountId, AiChatRequest request, string idempotencyKey, CancellationToken cancellationToken = default)
        {
            ReserveCount++;
            return Task.FromResult(new BillingUsageReservation("reservation-1", accountId, "ai", "chat", 3, 10, "test-policy", true));
        }

        public AiUsageCharge CalculateCharge(BillingUsageReservation reservation, AiUsageMetadata? usage) =>
            new(3, reservation.PricingPolicyVersion, false, 10, 0, 0, 5);

        public Task<BillingUsageCommitResponse?> CommitAsync(BillingUsageReservation reservation, AiChatResponse response, AiUsageCharge charge, CancellationToken cancellationToken = default)
        {
            CommitCount++;
            if (CommitFailuresRemaining-- > 0)
            {
                throw new InvalidOperationException("Commit unavailable.");
            }

            return Task.FromResult<BillingUsageCommitResponse?>(new BillingUsageCommitResponse("usage-1", reservation.ReservationId, charge.Credits, 7));
        }

        public Task ReleaseAsync(BillingUsageReservation reservation, string reason, CancellationToken cancellationToken = default)
        {
            ReleaseCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class UnusedToolExecutor : IAiToolExecutor
    {
        public Task<AiToolResult> ExecuteAsync(AiToolCall call, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class ReservationRejected : Exception, IBillingReservationFailure
    {
        public bool ReservationDefinitelyRejected => true;
    }

    private sealed class AllowAllFeatureGate : IBillingFeatureGate
    {
        public Task EnsureWorkspaceAccessAllowedAsync(string accountId, CancellationToken cancellationToken = default, bool forceRefresh = false) => Task.CompletedTask;
        public Task EnsureAiAssistantAllowedAsync(string accountId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureWorkspaceCreationAllowedAsync(string accountId, int currentWorkspaceCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<WorkspaceCreationPolicy> GetWorkspaceCreationPolicyAsync(string accountId, CancellationToken cancellationToken = default) =>
            Task.FromResult(WorkspaceCreationPolicy.Unlimited);
        public Task EnsureBoardCreationAllowedAsync(string accountId, int currentBoardCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureTaskCreationAllowedAsync(string accountId, int currentTaskCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureListCreationAllowedAsync(string accountId, int currentListCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureListItemCreationAllowedAsync(string accountId, int currentListItemCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureMicrosoftTodoAllowedAsync(string accountId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureWorkspaceImportAllowedAsync(string accountId, int currentWorkspaceCount, int currentBoardCount, int currentTaskCount, int currentListCount, int currentListItemCount, int incomingWorkspaceCount, int incomingBoardCount, int incomingTaskCount, int incomingListCount, int incomingListItemCount, int incomingAttachmentCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<AttachmentStoragePolicy> GetAttachmentStoragePolicyAsync(string accountId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AttachmentStoragePolicy(true, null, false));
    }
}
