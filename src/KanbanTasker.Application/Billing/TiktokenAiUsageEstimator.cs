using KanbanTasker.AI.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.ML.Tokenizers;

namespace KanbanTasker.Application.Billing;

public sealed class TiktokenAiUsageEstimator(IOptions<BillingUsageOptions> options) : IAiUsageEstimator
{
    private readonly BillingUsageOptions _options = options.Value;
    private readonly Lazy<Tokenizer?> _tokenizer = new(() => CreateTokenizer(options.Value), LazyThreadSafetyMode.ExecutionAndPublication);

    public AiUsageEstimate Estimate(AiChatRequest request)
    {
        // OpenAI input usage includes Kora's instructions, tool names/descriptions,
        // strict JSON schemas, and request-envelope tokens in addition to conversation
        // messages. Reserve bounded provider overhead so the client-facing maximum
        // remains conservative without coupling Application to the OpenAI SDK.
        var estimatedInputTokens = checked(
            CountInputTokens(request.Messages) + Math.Max(0, _options.AiChatProviderInputOverheadTokens));
        var weightedTokens = (int)Math.Ceiling(
            (estimatedInputTokens * Math.Max(0, _options.AiChatCacheWriteTokenWeight)) +
            (_options.AiChatEstimatedOutputTokens * Math.Max(0, _options.AiChatOutputTokenWeight)));
        var variableCredits = UnitCount(weightedTokens, _options.AiChatWeightedTokenUnit);
        var credits = _options.AiChatBaseCredits + variableCredits;

        return new AiUsageEstimate(
            Math.Max(Math.Max(1, _options.AiChatMinimumCompletedCredits), credits),
            estimatedInputTokens,
            _options.AiChatEstimatedOutputTokens,
            new AiUsageEstimateBreakdown(
                _options.AiChatBaseCredits,
                estimatedInputTokens,
                0,
                _options.AiChatEstimatedOutputTokens,
                _options.AiChatCacheWriteTokenWeight,
                _options.AiChatOutputTokenWeight,
                weightedTokens,
                _options.AiChatWeightedTokenUnit,
                variableCredits));
    }

    public AiUsageCharge CalculateActual(AiUsageMetadata? usage, int reservedQuantity)
    {
        var policyVersion = _options.AiChatPricingPolicyVersion.Trim();
        if (usage?.InputTokens is not >= 0 || usage.OutputTokens is not >= 0)
        {
            return FallbackCharge(reservedQuantity, policyVersion, usage);
        }

        var inputTokens = usage.InputTokens.Value;
        if (usage.TotalTokens is < 0 ||
            usage.TotalTokens is { } totalTokens && totalTokens != inputTokens + usage.OutputTokens.Value)
        {
            return FallbackCharge(reservedQuantity, policyVersion, usage);
        }
        var cachedInputTokens = usage.CachedInputTokens ?? 0;
        var cacheWriteTokens = usage.CacheWriteTokens;
        if (cachedInputTokens < 0 || cachedInputTokens > inputTokens || cacheWriteTokens is < 0)
        {
            return FallbackCharge(reservedQuantity, policyVersion, usage);
        }

        // The current SDK does not expose cache writes as a typed field. If OpenAI omits
        // it, price the non-cached portion at the more conservative cache-write rate.
        var effectiveCacheWriteTokens = cacheWriteTokens ?? (inputTokens - cachedInputTokens);
        if (cachedInputTokens + effectiveCacheWriteTokens > inputTokens)
        {
            return FallbackCharge(reservedQuantity, policyVersion, usage);
        }

        var freshInputTokens = inputTokens - cachedInputTokens - effectiveCacheWriteTokens;
        var weightedTokens =
            (freshInputTokens * Math.Max(0, _options.AiChatFreshInputTokenWeight)) +
            (cachedInputTokens * Math.Max(0, _options.AiChatCachedInputTokenWeight)) +
            (effectiveCacheWriteTokens * Math.Max(0, _options.AiChatCacheWriteTokenWeight)) +
            (usage.OutputTokens.Value * Math.Max(0, _options.AiChatOutputTokenWeight));
        var variableCredits = UnitCount((int)Math.Ceiling(weightedTokens), _options.AiChatWeightedTokenUnit);
        var calculated = Math.Max(
            Math.Max(1, _options.AiChatMinimumCompletedCredits),
            _options.AiChatBaseCredits + variableCredits);
        if (calculated > reservedQuantity)
        {
            return FallbackCharge(reservedQuantity, policyVersion, usage);
        }

        return new AiUsageCharge(
            calculated,
            policyVersion,
            false,
            inputTokens,
            cachedInputTokens,
            cacheWriteTokens,
            usage.OutputTokens);
    }

    public int EstimateResponseTokens(AiChatResponse response)
    {
        if (response.Usage?.OutputTokens is > 0)
        {
            return response.Usage.OutputTokens.Value;
        }

        var responseText = string.Join('\n', new[]
            {
                response.AssistantMessage,
                string.Join('\n', response.ToolResults.Select(result => result.Content)),
                string.Join('\n', response.PendingActions.Select(action => action.Description))
            }
            .Where(text => !string.IsNullOrWhiteSpace(text)));
        return CountTokens(responseText);
    }

    private int CountTokens(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 1;
        }

        try
        {
            return Math.Max(1, _tokenizer.Value?.CountTokens(text) ?? ApproximateTokenCount(text));
        }
        catch
        {
            return ApproximateTokenCount(text);
        }
    }

    private int CountInputTokens(IReadOnlyList<AiChatMessage> messages)
    {
        if (messages.Count == 0)
        {
            return 1;
        }

        return Math.Max(1, messages.Sum(message => CountTokens($"{message.Role}: {message.Content}")));
    }

    private static int UnitCount(int tokenCount, int unitSize)
        => unitSize <= 0 ? 0 : (int)Math.Ceiling(tokenCount / (double)unitSize);

    private static int ApproximateTokenCount(string text)
        => Math.Max(1, (int)Math.Ceiling(text.Length / 4.0));

    private static Tokenizer? CreateTokenizer(BillingUsageOptions options)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(options.TokenizerModel)
                ? TiktokenTokenizer.CreateForModel(options.TokenizerModel)
                : TiktokenTokenizer.CreateForEncoding(options.TokenizerEncoding);
        }
        catch
        {
            return null;
        }
    }

    private static AiUsageCharge FallbackCharge(
        int reservedQuantity,
        string policyVersion,
        AiUsageMetadata? usage) => new(
            Math.Max(0, reservedQuantity),
            policyVersion,
            true,
            usage?.InputTokens,
            usage?.CachedInputTokens,
            usage?.CacheWriteTokens,
            usage?.OutputTokens);
}
