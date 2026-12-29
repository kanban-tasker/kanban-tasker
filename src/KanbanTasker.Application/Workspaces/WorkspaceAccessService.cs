using KanbanTasker.Application.Billing;

namespace KanbanTasker.Application.Workspaces;

public sealed class WorkspaceAccessService(
    IWorkspaceProvisioningService workspaceProvisioningService,
    IBillingFeatureGate billingFeatureGate) : IWorkspaceAccessService
{
    public Task<WorkspaceSession> GetDefaultWorkspaceAsync(CancellationToken cancellationToken = default)
    {
        return GetDefaultWorkspaceAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
    }

    public Task<WorkspaceSession> GetWorkspaceAsync(int workspaceId, CancellationToken cancellationToken = default)
    {
        return GetWorkspaceAsync(workspaceId, workspaceProvisioningService, billingFeatureGate, cancellationToken);
    }

    public Task<int> GetOrProvisionUserProfileIdAsync(CancellationToken cancellationToken = default)
    {
        return GetOrProvisionUserProfileIdAsync(workspaceProvisioningService, billingFeatureGate, cancellationToken);
    }

    // Existing transport helpers retain their injected collaborators during the incremental extraction.
    public static async Task<WorkspaceSession> GetDefaultWorkspaceAsync(
        IWorkspaceProvisioningService workspaceProvisioningService,
        IBillingFeatureGate billingFeatureGate,
        CancellationToken cancellationToken = default)
    {
        var session = await workspaceProvisioningService.GetDefaultWorkspaceAsync(cancellationToken);
        await billingFeatureGate.EnsureWorkspaceAccessAllowedAsync(
            session.UserProfileId.ToString(),
            cancellationToken);

        return session;
    }

    public static async Task<WorkspaceSession> GetWorkspaceAsync(
        int workspaceId,
        IWorkspaceProvisioningService workspaceProvisioningService,
        IBillingFeatureGate billingFeatureGate,
        CancellationToken cancellationToken = default)
    {
        var session = await workspaceProvisioningService.GetWorkspaceAsync(workspaceId, cancellationToken);
        await billingFeatureGate.EnsureWorkspaceAccessAllowedAsync(
            session.UserProfileId.ToString(),
            cancellationToken);

        return session;
    }

    public static async Task<int> GetOrProvisionUserProfileIdAsync(
        IWorkspaceProvisioningService workspaceProvisioningService,
        IBillingFeatureGate billingFeatureGate,
        CancellationToken cancellationToken = default)
    {
        var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
        await billingFeatureGate.EnsureWorkspaceAccessAllowedAsync(
            userProfileId.ToString(),
            cancellationToken);

        return userProfileId;
    }
}
