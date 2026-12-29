using System.Text.Json;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Billing;
using KanbanTasker.Shared.Dto;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace KanbanTasker.Application.Tests.Billing;

public sealed class DurableBillingUsageGateTests
{
    [Fact]
    public async Task ReservationReplay_UsesFrozenPayloadDespiteConfigurationAndEstimatorChanges()
    {
        var gateway = new RecordingGateway();
        var options = new BillingUsageOptions { MeterCode = "original", AiChatPricingPolicyVersion = "policy-original" };
        var estimator = new Estimator();
        var gate = Create(gateway, estimator, options);
        var prepared = gate.PrepareReservation("17", new AiChatRequest([new("user", "hello")], "42", "9"), "stable-id");
        var serialized = JsonSerializer.Serialize(prepared);
        await Assert.ThrowsAsync<IOException>(() => gate.ReservePreparedAsync(prepared));

        options.MeterCode = "changed";
        options.AiChatPricingPolicyVersion = "policy-changed";
        estimator.Credits = 100;
        var restored = JsonSerializer.Deserialize<PreparedAiUsageReservation>(serialized)!;
        var reservation = await gate.ReservePreparedAsync(restored);

        Assert.Equal(2, gateway.ReserveRequests.Count);
        Assert.Equal(gateway.ReserveRequests[0], gateway.ReserveRequests[1]);
        Assert.Equal("policy-original", reservation.PricingPolicyVersion);
        Assert.Equal("original", reservation.MeterCode);
        Assert.Equal(7, reservation.EstimatedQuantity);
        Assert.Equal(1, estimator.EstimateCalls);
    }

    [Fact]
    public async Task CommitReplay_PreservesChargeTokensAndToolMetadataAfterLostResponse()
    {
        var gateway = new RecordingGateway();
        var options = new BillingUsageOptions { AiChatChargingMode = "actual" };
        var gate = Create(gateway, new Estimator(), options);
        var response = new AiChatResponse("reply", [], [new AiToolResult("test", true, "done")], new(12, 5, 17, "test-model"));
        var prepared = gate.PrepareCommit(new("reservation", "17", "credits", "chat", 7, 20, "policy", true),
            response, new(3, "policy", false, 12, 0, 0, 5));
        var serialized = JsonSerializer.Serialize(prepared);
        await Assert.ThrowsAsync<IOException>(() => gate.CommitPreparedAsync(prepared));
        Assert.Equal("17", prepared.AccountId);

        options.AiChatChargingMode = "reserved";
        var result = await gate.CommitPreparedAsync(JsonSerializer.Deserialize<PreparedAiUsageCommit>(serialized)!);
        Assert.Equal(3, result!.CommittedQuantity);
        Assert.Equal(2, gateway.CommitRequests.Count);
        Assert.Equal(gateway.CommitRequests[0], gateway.CommitRequests[1]);
        Assert.Contains("\"tool_result_count\":1", gateway.CommitRequests[1]);
        Assert.Equal(["17", "17"], gateway.CommitAccounts);
    }

    [Fact]
    public async Task DisabledGateway_CannotPretendAnAcceptedEnabledOperationCompleted()
    {
        var gateway = new RecordingGateway();
        var gate = Create(gateway, new Estimator(), new());
        var prepared = gate.PrepareReservation("17", new AiChatRequest([new("user", "hello")]), "stable-id");
        gateway.IsEnabled = false;
        await Assert.ThrowsAsync<BillingRecoveryUnavailableException>(() => gate.ReservePreparedAsync(prepared));
        await Assert.ThrowsAsync<BillingRecoveryUnavailableException>(() => gate.CommitPreparedAsync(
            new(1, true, new("reservation", "commit", 3))));
        await Assert.ThrowsAsync<BillingRecoveryUnavailableException>(() => gate.ReleaseAsync(
            new("reservation", "17", "credits", "chat", 7, 20, "policy", true), "interrupted"));
        Assert.Empty(gateway.ReserveRequests);
        Assert.Empty(gateway.CommitRequests);
    }

    [Fact]
    public async Task LocalDisabledPreparation_RemainsStableAndNeverCallsBilling()
    {
        var gateway = new RecordingGateway { IsEnabled = false };
        var estimator = new Estimator();
        var gate = Create(gateway, estimator, new());
        var prepared = gate.PrepareReservation("17", new AiChatRequest([new("user", "hello")]), "stable-id");
        var first = await gate.ReservePreparedAsync(prepared);
        gateway.IsEnabled = true;
        var replay = await gate.ReservePreparedAsync(prepared);
        Assert.Equal(first, replay);
        Assert.False(replay.IsEnabled);
        Assert.Equal(0, estimator.EstimateCalls);
        Assert.Equal(0, prepared.Request.Quantity);
        Assert.Equal(0, gate.CalculateCharge(replay, new(19, 1, 20, "test")).Credits);
        Assert.Equal(0, replay.EstimatedQuantity);
        Assert.Null(await gate.CommitPreparedAsync(gate.PrepareCommit(replay,
            new("reply", [], []), new(0, "local", false, null, null, null, null))));
        Assert.Empty(gateway.ReserveRequests);
        Assert.Empty(gateway.CommitRequests);
    }

    private static BillingUsageGate Create(IBillingGateway gateway, IAiUsageEstimator estimator, BillingUsageOptions options) =>
        new(gateway, estimator, Options.Create(options), NullLogger<BillingUsageGate>.Instance);

    private sealed class Estimator : IAiUsageEstimator
    {
        public int Credits { get; set; } = 7;
        public int EstimateCalls { get; private set; }

        public AiUsageEstimate Estimate(AiChatRequest request)
        {
            EstimateCalls++;
            return new(Credits, 20, 30, new(1, 20, 0, 30, 1.25, 6, 200, 100, Credits - 1));
        }

        public AiUsageCharge CalculateActual(AiUsageMetadata? usage, int reservedQuantity) =>
            new(3, "policy", false, 12, 0, 0, 5);

        public int EstimateResponseTokens(AiChatResponse response) => 5;
    }

    private sealed class RecordingGateway : IBillingGateway
    {
        public bool IsEnabled { get; set; } = true;
        public List<string> ReserveRequests { get; } = [];
        public List<string> CommitRequests { get; } = [];
        public List<string> CommitAccounts { get; } = [];

        public Task<BillingUsageCommitResponse> CommitUsageAsync(string accountId, BillingUsageCommitRequest request, CancellationToken cancellationToken = default)
        {
            CommitAccounts.Add(accountId);
            return CommitUsageAsync(request, cancellationToken);
        }

        public Task<BillingUsageReserveResponse> ReserveUsageAsync(string accountId, BillingUsageReserveRequest request, CancellationToken cancellationToken = default)
        {
            ReserveRequests.Add(JsonSerializer.Serialize(request));
            if (ReserveRequests.Count == 1) throw new IOException("Injected lost reservation response.");
            return Task.FromResult(new BillingUsageReserveResponse("reservation", "kanban_tasker", accountId,
                request.MeterCode, request.FeatureKey, request.Quantity, DateTimeOffset.UtcNow.AddMinutes(5), "reserved"));
        }

        public Task<BillingUsageCommitResponse> CommitUsageAsync(BillingUsageCommitRequest request, CancellationToken cancellationToken = default)
        {
            CommitRequests.Add(JsonSerializer.Serialize(request));
            if (CommitRequests.Count == 1) throw new IOException("Injected lost commit response.");
            return Task.FromResult(new BillingUsageCommitResponse("usage", request.ReservationId, request.ActualQuantity!.Value, 20));
        }

        public Task ReleaseUsageAsync(BillingUsageReleaseRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<BillingPlan>> GetPlansAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingStatus> GetStatusAsync(string accountId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingStatus> GetStatusAsync(string accountId, bool forceRefresh, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingEntitlements> GetEntitlementsAsync(string accountId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingEntitlements> GetEntitlementsAsync(string accountId, bool forceRefresh, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingCheckoutResponse> CreateCheckoutSessionAsync(string accountId, string email, string displayName, BillingCheckoutRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingCheckoutFinalizeResponse> FinalizeCheckoutSessionAsync(string accountId, BillingCheckoutFinalizeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingPortalResponse> CreatePortalSessionAsync(string accountId, BillingPortalRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task UpdateAccountContactAsync(string accountId, string email, string displayName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingUsageQuoteResponse> QuoteUsageAsync(string accountId, BillingUsageQuoteRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingUsageSummary> GetUsageSummaryAsync(string accountId, string? meterCode = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AppleTransactionVerifyResponse> VerifyAppleTransactionAsync(string accountId, string email, string displayName, AppleTransactionVerifyRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BillingAccountDeletionResultDto> DeleteAccountAsync(string accountId, BillingAccountDeletionRequestDto request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
