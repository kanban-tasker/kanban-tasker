using KanbanTasker.Api.SharedState;

namespace KanbanTasker.Api.RateLimiting;

/// <summary>Dedicated security-counter connection; never share its eviction budget with caches.</summary>
public sealed class RedisRateLimitOptions : RedisConnectionOptions
{
    public const string SectionName = "SharedState:RateLimits";

    public string Deployment { get; init; } = "";
    public int MaximumCallersPerShard { get; init; } = 2_048;

    public override void Validate(string environment)
    {
        base.Validate(environment);
        if (!IsName(Deployment) || MaximumCallersPerShard is < 1 or > 16_384)
            throw new InvalidOperationException("Redis requires a stable deployment namespace and bounded counter capacity.");
    }
}
