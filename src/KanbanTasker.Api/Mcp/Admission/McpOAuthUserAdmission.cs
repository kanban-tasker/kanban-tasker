using KanbanTasker.Api.RateLimiting;

namespace KanbanTasker.Api.Mcp.Admission;

/// <summary>Called only after the browser or protocol principal and live grant are verified.</summary>
public sealed class McpOAuthUserAdmission(IRequestRateLimiter limiter)
{
    public ValueTask<RateLimitDecision> AcquireAsync(int verifiedProfileId, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(verifiedProfileId);
        var digest = RequestRateLimitPolicies.ProfileDigest(verifiedProfileId);
        return limiter.AcquireAsync(new RateLimitRequest(McpAdmissionRules.OAuthUser, digest), cancellationToken);
    }
}
