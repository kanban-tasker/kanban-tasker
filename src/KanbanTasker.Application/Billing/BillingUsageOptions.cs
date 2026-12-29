namespace KanbanTasker.Application.Billing;

public sealed class BillingUsageOptions
{
    public string MeterCode { get; set; } = "ai_credits";

    public string AiChatFeatureKey { get; set; } = "ai.chat";

    public string TokenizerModel { get; set; } = "gpt-4o";

    public string TokenizerEncoding { get; set; } = "o200k_base";

    public int AiChatBaseCredits { get; set; } = 1;

    public int AiChatInputTokenUnit { get; set; } = 2_500;

    public int AiChatOutputTokenUnit { get; set; } = 2_500;

    public int AiChatCreditsPerInputTokenUnit { get; set; } = 1;

    public int AiChatCreditsPerOutputTokenUnit { get; set; } = 6;

    public int AiChatWeightedTokenUnit { get; set; } = 2_500;

    public double AiChatOutputTokenWeight { get; set; } = 6;

    public double AiChatCachedHistoryWeight { get; set; } = 0.10;

    public int AiChatEstimatedOutputTokens { get; set; } = 2_000;

    public int AiChatProviderInputOverheadTokens { get; set; } = 4_000;

    public string AiChatPricingPolicyVersion { get; set; } = "luna-2026-08-v1";

    public string AiChatChargingMode { get; set; } = "actual";

    public int AiChatMinimumCompletedCredits { get; set; } = 3;

    public double AiChatFreshInputTokenWeight { get; set; } = 1.0;

    public double AiChatCachedInputTokenWeight { get; set; } = 0.10;

    public double AiChatCacheWriteTokenWeight { get; set; } = 1.25;

    // Kept for older local appsettings files; token units above are the canonical v1 fields.
    public int AiChatContextUnitCharacters { get; set; } = 10_000;

    public int AiChatCreditsPerContextUnit { get; set; } = 1;

    public int AiChatEstimatedOutputCredits { get; set; } = 0;
}
