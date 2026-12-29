using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Billing;
using Microsoft.Extensions.Options;
using Xunit;

namespace KanbanTasker.Application.Tests.Billing;

public sealed class TiktokenAiUsageEstimatorTests
{
    [Fact]
    public void Estimate_ShortPrompt_UsesDefaultBaseAndResponseWeight()
    {
        var subject = CreateSubject();

        var result = subject.Estimate(new AiChatRequest(
            [new AiChatMessage("system", "Workspace context."), new AiChatMessage("user", "hello")]));

        Assert.Equal(8, result.Credits);
        Assert.Equal(1, result.Breakdown.BaseCredits);
        Assert.Equal(2_000, result.Breakdown.EstimatedOutputTokens);
        Assert.Equal(6, result.Breakdown.OutputTokenWeight);
        Assert.True(result.Breakdown.FreshInputTokens > 0);
    }

    [Fact]
    public void Estimate_LargerPrompt_IncreasesBeforeTenThousandTokens()
    {
        var subject = CreateSubject();
        var shortResult = subject.Estimate(new AiChatRequest(
            [new AiChatMessage("system", "Context."), new AiChatMessage("user", "Summarize this.")]));
        var largerResult = subject.Estimate(new AiChatRequest(
            [new AiChatMessage("system", "Context."), new AiChatMessage("user", string.Join(" ", Enumerable.Repeat("planning", 4_000)))]));

        Assert.True(largerResult.Credits > shortResult.Credits);
        Assert.True(largerResult.Breakdown.FreshInputTokens > shortResult.Breakdown.FreshInputTokens);
    }

    [Fact]
    public void Estimate_PriorConversationHistory_IsReservedAtConservativeCacheWriteWeight()
    {
        var messages = new[]
        {
            new AiChatMessage("system", "Workspace context."),
            new AiChatMessage("assistant", string.Join(" ", Enumerable.Repeat("previous", 2_000))),
            new AiChatMessage("user", "What changed?")
        };
        var subject = CreateSubject();

        var result = subject.Estimate(new AiChatRequest(messages));

        Assert.Equal(0, result.Breakdown.CachedInputTokens);
        Assert.Equal(1.25, result.Breakdown.CachedInputWeight);
        Assert.True(result.Breakdown.FreshInputTokens > 0);
    }

    [Fact]
    public void Estimate_BaseCreditsCanBeZeroButMinimumCompletedChargeRemainsThree()
    {
        var subject = CreateSubject(new BillingUsageOptions
        {
            AiChatBaseCredits = 0,
            AiChatEstimatedOutputTokens = 0
        });

        var result = subject.Estimate(new AiChatRequest([new AiChatMessage("user", "tiny")]));

        Assert.Equal(0, result.Breakdown.BaseCredits);
        Assert.Equal(3, result.Credits);
    }

    [Fact]
    public void CalculateActual_ShortResponse_UsesThreeCreditFloor()
    {
        var subject = CreateSubject();

        var result = subject.CalculateActual(
            new AiUsageMetadata(1_082, 53, 1_135, "gpt-5.6-luna", 0, 0),
            reservedQuantity: 6);

        Assert.Equal(3, result.Credits);
        Assert.False(result.UsedFallback);
        Assert.Equal("luna-2026-08-v1", result.PricingPolicyVersion);
    }

    [Fact]
    public void CalculateActual_UsesAllLunaWeightsAndRoundUp()
    {
        var subject = CreateSubject();

        var result = subject.CalculateActual(
            new AiUsageMetadata(10_000, 1_000, 11_000, "gpt-5.6-luna", 2_000, 1_000),
            reservedQuantity: 20);

        // 7,000 fresh + 200 cached + 1,250 cache write + 6,000 output = 14,450.
        Assert.Equal(7, result.Credits);
        Assert.False(result.UsedFallback);
    }

    [Fact]
    public void CalculateActual_MissingCacheWriteUsage_PricesNonCachedInputConservatively()
    {
        var subject = CreateSubject();

        var result = subject.CalculateActual(
            new AiUsageMetadata(10_000, 1_000, 11_000, "gpt-5.6-luna", 2_000, null),
            reservedQuantity: 20);

        Assert.Equal(8, result.Credits);
        Assert.False(result.UsedFallback);
    }

    [Fact]
    public void CalculateActual_MalformedOrOverReservationUsage_CommitsReservedCeiling()
    {
        var subject = CreateSubject();

        var malformed = subject.CalculateActual(
            new AiUsageMetadata(100, 20, 120, "gpt-5.6-luna", 101, 0),
            reservedQuantity: 6);
        var overCeiling = subject.CalculateActual(
            new AiUsageMetadata(100_000, 2_000, 102_000, "gpt-5.6-luna", 0, 0),
            reservedQuantity: 6);

        Assert.Equal(6, malformed.Credits);
        Assert.True(malformed.UsedFallback);
        Assert.Equal(6, overCeiling.Credits);
        Assert.True(overCeiling.UsedFallback);
    }

    [Fact]
    public void CalculateActual_InconsistentTotalUsage_CommitsReservedCeiling()
    {
        var subject = CreateSubject();

        var result = subject.CalculateActual(
            new AiUsageMetadata(1_000, 100, 999, "gpt-5.6-luna", 0, 0),
            reservedQuantity: 8);

        Assert.Equal(8, result.Credits);
        Assert.True(result.UsedFallback);
    }

    [Fact]
    public void Estimate_IsNeverBelowFinalChargeWithinConfiguredOutputCap()
    {
        var subject = CreateSubject();
        var request = new AiChatRequest([
            new AiChatMessage("system", string.Join(' ', Enumerable.Repeat("workspace", 1_000))),
            new AiChatMessage("user", "Plan the next release.")
        ]);
        var estimate = subject.Estimate(request);

        for (var cached = 0; cached <= estimate.EstimatedInputTokens; cached += Math.Max(1, estimate.EstimatedInputTokens / 5))
        {
            var usage = new AiUsageMetadata(
                estimate.EstimatedInputTokens,
                2_000,
                estimate.EstimatedInputTokens + 2_000,
                "gpt-5.6-luna",
                cached,
                estimate.EstimatedInputTokens - cached);
            var actual = subject.CalculateActual(usage, estimate.Credits);

            Assert.True(actual.Credits <= estimate.Credits);
        }
    }

    private static TiktokenAiUsageEstimator CreateSubject(BillingUsageOptions? options = null)
        => new(Options.Create(options ?? new BillingUsageOptions()));
}
