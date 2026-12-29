namespace KanbanTasker.Api.RateLimiting;

public enum RateLimitOutcome
{
    Granted,
    Exhausted,
    Unavailable
}

public sealed record RateLimitDecision(RateLimitOutcome Outcome, TimeSpan RetryAfter)
{
    public static RateLimitDecision Granted { get; } = new(RateLimitOutcome.Granted, TimeSpan.Zero);
    public static RateLimitDecision Unavailable { get; } = new(RateLimitOutcome.Unavailable, TimeSpan.FromSeconds(1));
}

public sealed record RateLimitRule(string Name, int PermitLimit, TimeSpan Window, int QueueLimit = 0);

public sealed record RateLimitRequest(RateLimitRule Rule, string CallerDigest);

/// <summary>Acquires a single permit asynchronously; callers compose global and endpoint budgets in order.</summary>
public interface IRequestRateLimiter
{
    ValueTask<RateLimitDecision> AcquireAsync(RateLimitRequest request, CancellationToken cancellationToken);
}
