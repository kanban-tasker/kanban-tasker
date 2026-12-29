using System.Globalization;
using KanbanTasker.Api.RateLimiting;
using Microsoft.Extensions.Caching.Memory;

namespace KanbanTasker.Api.Mcp.Admission;

/// <summary>Bounds work before authentication, including incomplete requests, and remembers
/// exhausted peer budgets. Neither decision supplies a caller identity.</summary>
internal sealed class McpPeerAdmission : IDisposable
{
    private readonly MemoryCache denied = new(new MemoryCacheOptions { SizeLimit = 4096 });

    // All starts, including canceled bodies and failed or interrupted validation, have an
    // inexpensive pre-authentication bound. No remote calls or credential-derived keys here.
    private static readonly RateLimitRule Starts = new("mcp-peer-starts", 512, TimeSpan.FromSeconds(1));
    private readonly MemoryRequestRateLimiter starts = new(maximumPartitions: 4096);

    public ValueTask<RateLimitDecision> CheckStartAsync(string digest, CancellationToken cancellationToken) =>
        starts.AcquireAsync(new(Starts, digest), cancellationToken);

    public RateLimitDecision? CachedPeerDenial(string digest) =>
        denied.TryGetValue(digest, out DateTimeOffset until)
            ? new RateLimitDecision(RateLimitOutcome.Exhausted, until - DateTimeOffset.UtcNow)
            : null;

    public void Remember(string digest, DateTimeOffset until) =>
        denied.Set(digest, until, new MemoryCacheEntryOptions { AbsoluteExpiration = until, Size = 1 });

    public void Dispose()
    {
        starts.Dispose();
        denied.Dispose();
    }
}

/// <summary>One distributed transport charge per request. A presented bearer is charged
/// to its verified account on success, or to the source IP on failure.</summary>
internal sealed class McpTransportAdmission(IRequestRateLimiter limiter, RequestRateLimitPolicies policies, McpPeerAdmission peers)
{
    private bool charged;

    public async ValueTask<bool> StartAsync(HttpContext http)
    {
        var authorization = http.Request.Headers.Authorization;
        bool bearer = authorization.Count == 1 && authorization[0] is { Length: > 7 } value &&
            value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);
        var peer = policies.Global(http).CallerDigest;
        var decision = await peers.CheckStartAsync(peer, http.RequestAborted);
        if (decision.Outcome != RateLimitOutcome.Granted)
        {
            Reject(http, decision);
            return false;
        }
        return bearer || await ChargeAsync(http);
    }

    public async ValueTask<bool> ChargeAsync(HttpContext http, int? verifiedProfileId = null)
    {
        if (charged) return true;
        var digest = verifiedProfileId.HasValue
            ? RequestRateLimitPolicies.ProfileDigest(verifiedProfileId.Value)
            : policies.Global(http).CallerDigest;
        // A failed credential can exhaust the IP budget. Other accounts behind that
        // address must still be able to authenticate and use their own budgets.
        if (!verifiedProfileId.HasValue && peers.CachedPeerDenial(digest) is { } denied)
        {
            Reject(http, denied);
            return false;
        }
        var decision = await limiter.AcquireAsync(new(McpAdmissionRules.Transport, digest), http.RequestAborted);
        if (decision.Outcome == RateLimitOutcome.Granted)
        {
            charged = true;
            return true;
        }
        if (!verifiedProfileId.HasValue && decision.Outcome == RateLimitOutcome.Exhausted && decision.RetryAfter > TimeSpan.Zero)
            peers.Remember(digest, DateTimeOffset.UtcNow + decision.RetryAfter);
        Reject(http, decision);
        return false;
    }

    private static void Reject(HttpContext http, RateLimitDecision decision)
    {
        http.Response.StatusCode = decision.Outcome == RateLimitOutcome.Exhausted ? 429 : 503;
        http.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(decision.RetryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
    }
}
