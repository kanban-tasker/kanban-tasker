using KanbanTasker.Api.Auth;
using KanbanTasker.Application.DelegatedAccess;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Mcp.Authorization;

public sealed class McpEnvironmentPolicy(
    EnvironmentAccessPolicy environmentAccess,
    IOptionsMonitor<McpOptions> options) : IDelegatedEnvironmentPolicy
{
    public async Task EnsureAllowedAsync(int userProfileId, CancellationToken cancellationToken)
    {
        var settings = options.CurrentValue;
        if (userProfileId <= 0 || !settings.Enabled || !settings.OAuthEnabled)
        {
            throw new DelegatedAccessDeniedException();
        }

        // Deliberately use the verified-profile API, not first-party principal shortcuts.
        await environmentAccess.EnsureProfileAllowedAsync(userProfileId, cancellationToken);
    }
}
