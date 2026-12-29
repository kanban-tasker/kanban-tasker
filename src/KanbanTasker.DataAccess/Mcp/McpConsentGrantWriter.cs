using System.Globalization;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;

namespace KanbanTasker.DataAccess.Mcp;

public sealed record McpConsentBinding(string HandleHash, string BrowserBindingHash, Guid RecoveryEpoch,
    int UserProfileId, string SessionBindingHash);

/// <summary>Atomically consumes consent and stores the linked framework/application authority.</summary>
public sealed class McpConsentGrantWriter(
    McpDbContext db,
    McpAuthorizationTransactionStore transactions,
    McpWorkspaceMembershipReader membership,
    IOpenIddictApplicationManager clients,
    IOpenIddictAuthorizationManager authorizations,
    TimeProvider timeProvider)
{
    public async Task<string?> CreateAsync(McpConsentBinding binding, string clientId, string resource,
        IReadOnlyCollection<string> scopes, IReadOnlyCollection<int> workspaceIds, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await transactions.ConsumeAsync(binding.HandleHash, binding.BrowserBindingHash, binding.RecoveryEpoch,
                binding.UserProfileId, binding.SessionBindingHash, cancellationToken))
        {
            return null;
        }

        // Current storage eligibility is checked again at the write boundary. Product
        // Billing/environment policy remains in Application and its API adapters.
        var accessible = await membership.ReadAccessibleActiveAsync(binding.UserProfileId, workspaceIds.ToArray(), cancellationToken);
        if (workspaceIds.Count is 0 or > 100 || !accessible.Select(row => row.Id).ToHashSet().SetEquals(workspaceIds))
        {
            return null;
        }

        var application = await clients.FindByClientIdAsync(clientId, cancellationToken);
        if (application is null)
        {
            return null;
        }

        await McpStorageCapacity.LockAsync(db, 2, cancellationToken);
        var now = timeProvider.GetUtcNow();
        if (await db.Grants.Take(McpStorageCapacity.MaximumStoredGrants).CountAsync(cancellationToken)
                >= McpStorageCapacity.MaximumStoredGrants ||
            await db.Grants.Where(item => item.UserProfileId == binding.UserProfileId && item.RevokedAt == null &&
                item.AbsoluteExpiresAt > now && item.InactivityExpiresAt > now)
                .Take(McpStorageCapacity.MaximumUserConnections).CountAsync(cancellationToken)
                >= McpStorageCapacity.MaximumUserConnections)
        {
            throw new McpStorageCapacityException();
        }

        var descriptor = new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = await clients.GetIdAsync(application, cancellationToken),
            Subject = binding.UserProfileId.ToString(CultureInfo.InvariantCulture),
            Status = OpenIddictConstants.Statuses.Valid,
            Type = OpenIddictConstants.AuthorizationTypes.Permanent,
            CreationDate = now
        };
        descriptor.Scopes.UnionWith(scopes);
        var authorization = await authorizations.CreateAsync(descriptor, cancellationToken);
        var authorizationId = await authorizations.GetIdAsync(authorization, cancellationToken)
            ?? throw new InvalidOperationException("The authorization store did not return an identifier.");

        db.Grants.Add(new McpGrantEntity
        {
            AuthorizationId = authorizationId,
            UserProfileId = binding.UserProfileId,
            ClientId = clientId,
            Resource = resource,
            Scopes = scopes.ToArray(),
            CreatedAt = now,
            AbsoluteExpiresAt = now.AddDays(90),
            InactivityExpiresAt = now.AddDays(30),
            RecoveryEpoch = binding.RecoveryEpoch,
            Workspaces = workspaceIds.Select(id => new McpGrantWorkspaceEntity { WorkspaceId = id }).ToArray()
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return authorizationId;
    }
}
