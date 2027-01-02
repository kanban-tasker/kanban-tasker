using System.Security.Cryptography;
using System.Text;
using System.Globalization;
using KanbanTasker.Api.Mcp.Authentication;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.RateLimiting;

/// <summary>Owns trusted account/IP partitions and finite budgets for either infrastructure adapter.</summary>
public sealed class RequestRateLimitPolicies
{
    private static readonly RateLimitRule GlobalRule = new("global", 120, TimeSpan.FromMinutes(1));
    private readonly RateLimitRule _authenticatedGlobalRule;
    private readonly IReadOnlyDictionary<string, Policy> _policies;
    private readonly IReadOnlyList<RateLimitRule> _additionalRules;

    public RequestRateLimitPolicies(IOptions<ApiRateLimitOptions> options, IEnumerable<RateLimitRule>? additionalRules = null)
    {
        _additionalRules = additionalRules?.DistinctBy(rule => rule.Name).ToArray() ?? [];
        var configured = options.Value;
        _authenticatedGlobalRule = Create("authenticated-global", configured.AuthenticatedGlobal).Rule;
        _policies = new Dictionary<string, Policy>(StringComparer.Ordinal)
        {
            [ApiRateLimitPolicies.AiAvailability] = Create(ApiRateLimitPolicies.AiAvailability, configured.AiAvailability, CallerKind.Ip),
            [ApiRateLimitPolicies.CollectionRead] = Create(ApiRateLimitPolicies.CollectionRead, configured.CollectionRead),
            [ApiRateLimitPolicies.CapabilityRead] = Create(ApiRateLimitPolicies.CapabilityRead, configured.CapabilityRead),
            [ApiRateLimitPolicies.WorkspaceDiscovery] = Create(ApiRateLimitPolicies.WorkspaceDiscovery, configured.WorkspaceDiscovery),
            [ApiRateLimitPolicies.AuthSession] = Create(ApiRateLimitPolicies.AuthSession, configured.AuthSession, CallerKind.Ip),
            [ApiRateLimitPolicies.SessionRefresh] = Create(ApiRateLimitPolicies.SessionRefresh, configured.SessionRefresh),
            [ApiRateLimitPolicies.BillingCheckout] = Create(ApiRateLimitPolicies.BillingCheckout, configured.BillingCheckout),
            [ApiRateLimitPolicies.BillingRefresh] = Create(ApiRateLimitPolicies.BillingRefresh, configured.BillingRefresh),
            [ApiRateLimitPolicies.BillingCatalog] = Create(ApiRateLimitPolicies.BillingCatalog, configured.BillingCatalog),
            [ApiRateLimitPolicies.BillingAppleResolution] = Create(ApiRateLimitPolicies.BillingAppleResolution,
                configured.BillingAppleResolution.Resolve(configured.BillingCatalog)),
            [ApiRateLimitPolicies.AttachmentUploadStart] = Create(ApiRateLimitPolicies.AttachmentUploadStart, configured.AttachmentUploadStart, CallerKind.UserAndIp),
            [ApiRateLimitPolicies.PushRegistration] = Create(ApiRateLimitPolicies.PushRegistration, configured.PushRegistration, CallerKind.UserAndIp),
            [ApiRateLimitPolicies.BillingEvents] = Create(ApiRateLimitPolicies.BillingEvents, configured.BillingEvents, CallerKind.Ip)
        };
    }

    public RateLimitRequest Global(HttpContext context) =>
        new(TrustedUserId(context) is null ? GlobalRule : _authenticatedGlobalRule, Digest(UserOrIp(context)));

    public IReadOnlyList<RateLimitRule> Rules => [GlobalRule, _authenticatedGlobalRule, .. _policies.Values.Select(policy => policy.Rule), .. _additionalRules];

    public RateLimitRequest Endpoint(HttpContext context, string policyName)
    {
        if (!_policies.TryGetValue(policyName, out var policy))
        {
            throw new InvalidOperationException("The endpoint references an unregistered rate-limit policy.");
        }

        var caller = policy.Caller switch
        {
            CallerKind.Ip => RemoteIp(context),
            CallerKind.UserAndIp => $"{UserOrIp(context)}:{RemoteIp(context)}",
            _ => UserOrIp(context)
        };

        return new RateLimitRequest(policy.Rule, Digest(caller));
    }

    private static Policy Create(string name, RateLimitBucketOptions bucket, CallerKind caller = CallerKind.UserOrIp) =>
        new(new RateLimitRule(name, Math.Max(1, bucket.PermitLimit),
            TimeSpan.FromSeconds(Math.Max(1, bucket.WindowSeconds)), Math.Max(0, bucket.QueueLimit)), caller);

    private static string UserOrIp(HttpContext context)
    {
        var userId = TrustedUserId(context);
        return userId is null ? RemoteIp(context) : $"user:{userId}";
    }

    private static string? TrustedUserId(HttpContext context)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<McpEndpointMetadata>() is not null)
        {
            // Only the validated request feature can identify an MCP caller. An app
            // cookie or a similarly named token claim must not select this partition.
            return context.Features.Get<McpRequestIdentity>()?.Context.UserProfileId
                .ToString(CultureInfo.InvariantCulture);
        }

        if (context.User.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        var claim = context.User.FindFirst("kt_uid");
        return claim?.Subject?.IsAuthenticated == true && !string.IsNullOrWhiteSpace(claim.Value) ? claim.Value : null;
    }

    internal static string ProfileDigest(int profileId) =>
        Digest("user:" + profileId.ToString(CultureInfo.InvariantCulture));

    private static string RemoteIp(HttpContext context)
    {
        // Forwarded headers are interpreted only by the trusted-proxy middleware.
        var address = context.Connection.RemoteIpAddress?.ToString();
        return string.IsNullOrWhiteSpace(address) ? "ip:unknown" : $"ip:{address}";
    }

    private static string Digest(string caller) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(caller)));

    private enum CallerKind
    {
        UserOrIp,
        Ip,
        UserAndIp
    }

    private sealed record Policy(RateLimitRule Rule, CallerKind Caller);
}
