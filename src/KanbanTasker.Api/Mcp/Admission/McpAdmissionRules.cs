using KanbanTasker.Api.RateLimiting;

namespace KanbanTasker.Api.Mcp.Admission;

internal static class McpAdmissionRules
{
    public static readonly RateLimitRule Transport = new("mcp-ingress", 120, TimeSpan.FromMinutes(1));
    public static readonly RateLimitRule OAuth = new("mcp-oauth-ingress", 60, TimeSpan.FromMinutes(1));
    public static readonly RateLimitRule OAuthUser = new("mcp-oauth-user", 30, TimeSpan.FromMinutes(1));
    public static readonly RateLimitRule Reads = new("mcp-reads", 60, TimeSpan.FromMinutes(1));
    public static readonly RateLimitRule Mutations = new("mcp-mutations", 20, TimeSpan.FromMinutes(1));
    public static IReadOnlyList<RateLimitRule> All { get; } = [Transport, OAuth, OAuthUser, Reads, Mutations];
}
