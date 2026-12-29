using System.Globalization;
using KanbanTasker.Application.Billing;

namespace KanbanTasker.Application.DelegatedAccess;

/// <summary>Rechecks live connection and existing product admission before issuing delegated credentials.</summary>
public sealed class DelegatedCredentialAccess(
    DelegatedAuthorizationService authorization,
    IBillingFeatureGate billing)
{
    public async Task<DelegatedGrantSnapshot> AuthorizeAsync(DelegatedExecutionContext context,
        CancellationToken cancellationToken)
    {
        var grant = await authorization.AuthorizeConnectionAsync(context, cancellationToken);

        // Existing workspace access applies Billing to the verified acting profile,
        // including members. Reuse that gate without selecting a default
        // workspace, provisioning a profile or performing one remote call per grant.
        await billing.EnsureWorkspaceAccessAllowedAsync(
            context.UserProfileId.ToString(CultureInfo.InvariantCulture), cancellationToken);

        return grant;
    }
}
