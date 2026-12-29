using System.Collections.Immutable;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.DataAccess.Mcp;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Mcp.Authorization;

public sealed class McpGrantReader(
    McpGrantStateReader reader,
    IOptionsMonitor<McpOptions> options) : IDelegatedGrantReader
{
    public async Task<DelegatedGrantSnapshot?> ReadAsync(string grantId, CancellationToken cancellationToken)
    {
        var settings = options.CurrentValue;
        if (!settings.Enabled || !settings.OAuthEnabled)
        {
            return null;
        }

        var grant = await reader.ReadAsync(grantId, cancellationToken);
        if (grant is null || grant.RecoveryEpoch != settings.RecoveryEpoch ||
            !string.Equals(grant.Resource, settings.Resource, StringComparison.Ordinal))
        {
            return null;
        }

        return new DelegatedGrantSnapshot(
            grant.Id,
            grant.UserProfileId,
            grant.ClientId,
            grant.Resource,
            grant.Scopes.ToImmutableHashSet(StringComparer.Ordinal),
            grant.AccessibleWorkspaceIds.ToImmutableHashSet(),
            grant.AbsoluteExpiresAt,
            grant.InactivityExpiresAt,
            grant.IsActive,
            grant.IsAccountActive,
            grant.IsClientActive && settings.ApprovedClientIds.Contains(grant.ClientId, StringComparer.Ordinal))
            { WritesEnabled = grant.WritesEnabled };
    }
}
