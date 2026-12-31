using System.Globalization;
using System.Text.RegularExpressions;
using StackExchange.Redis;

namespace KanbanTasker.Api.RateLimiting;

/// <summary>Atomic fixed windows using Redis time, persistent loss markers and bounded caller shards.</summary>
internal sealed class RedisRequestRateLimiter(
    RedisRateLimitConnection connection,
    RedisRateLimitOptions options,
    string environment,
    TimeSpan recoveryWindow) : IRequestRateLimiter
{
    internal const int ShardCount = 64;

    public async ValueTask<RateLimitDecision> AcquireAsync(RateLimitRequest request, CancellationToken cancellationToken)
    {
        Validate(request.Rule);
        if (!Regex.IsMatch(request.CallerDigest, "^[a-f0-9]{64}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
        {
            throw new ArgumentException("Rate-limit caller must be a normalized digest.", nameof(request));
        }

        var shard = int.Parse(request.CallerDigest.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) % ShardCount;
        return await ExecuteAsync(request.Rule, shard, request.CallerDigest, false, cancellationToken);
    }

    public async Task<bool> PrepareAsync(IEnumerable<RateLimitRule> rules, CancellationToken cancellationToken)
    {
        var ready = connection.IsReady;
        foreach (var rule in rules)
        {
            Validate(rule);
            for (var shard = 0; shard < ShardCount; shard++)
            {
                var result = await ExecuteAsync(rule, shard, "", true, cancellationToken);
                ready &= result.Outcome == RateLimitOutcome.Granted;
            }
        }

        return ready && connection.IsReady;
    }

    private async Task<RateLimitDecision> ExecuteAsync(
        RateLimitRule rule, int shard, string digest, bool preparing, CancellationToken cancellationToken)
    {
        var result = await connection.EvaluateAsync(RedisFixedWindowScript.Acquire,
            ShardKey(rule.Name, shard),
            [digest, rule.PermitLimit, (long)rule.Window.TotalMilliseconds, options.MaximumCallersPerShard,
                preparing ? 1 : 0, (long)recoveryWindow.TotalMilliseconds], preparing, cancellationToken);
        if (result is null)
        {
            return new RateLimitDecision(RateLimitOutcome.Unavailable, connection.RecoveryDelay);
        }

        try
        {
            var values = (long[])result!;
            if (values.Length != 2 || values[0] is < 0 or > 2 || values[1] < 0 || values[1] > TimeSpan.FromDays(1).TotalMilliseconds)
            {
                return RateLimitDecision.Unavailable;
            }

            return new RateLimitDecision((RateLimitOutcome)values[0], TimeSpan.FromMilliseconds(values[1]));
        }
        catch (InvalidCastException)
        {
            return RateLimitDecision.Unavailable;
        }
    }

    internal string ShardKey(string policy, int shard) => $"kanban:limits:v1:{{{environment}:{options.Deployment}:{policy}:{shard:x2}}}";

    private void Validate(RateLimitRule rule)
    {
        if (!Regex.IsMatch(rule.Name, "^[a-z0-9_-]{1,64}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)) ||
            rule.PermitLimit < 1 || rule.Window < TimeSpan.FromMilliseconds(1) || rule.Window > recoveryWindow || rule.QueueLimit != 0)
        {
            throw new InvalidOperationException("Redis policies require a bounded window, positive allowance and zero request queue.");
        }
    }
}
