using KanbanTasker.Application.Workspaces;

namespace KanbanTasker.Application.DelegatedAccess;

public interface IDelegatedWorkspaceMembership
{
    Task<IReadOnlyList<DelegatedWorkspace>> ReadAccessibleActiveAsync(int userProfileId, IReadOnlyCollection<int> workspaceIds,
        CancellationToken cancellationToken);

    Task<DelegatedWorkspaceChoicePage> ReadPageAsync(int userProfileId, int afterWorkspaceId,
        CancellationToken cancellationToken);
}

public sealed record DelegatedWorkspaceChoice(int Id, string Name);
public sealed record DelegatedWorkspaceChoicePage(IReadOnlyList<DelegatedWorkspaceChoice> Items, int? NextAfter);

/// <summary>Checks initial delegation without provisioning a profile or choosing a workspace.</summary>
public sealed class DelegatedConsentPolicy(
    IDelegatedEnvironmentPolicy environment,
    IDelegatedWorkspaceMembership membership,
    IWorkspaceAccessService workspaceAccess)
{
    public async Task<DelegatedWorkspaceChoicePage> ReadChoicesAsync(int verifiedProfileId, int afterWorkspaceId,
        CancellationToken cancellationToken)
    {
        if (verifiedProfileId <= 0 || afterWorkspaceId < 0)
        {
            throw new DelegatedAccessDeniedException();
        }

        await environment.EnsureAllowedAsync(verifiedProfileId, cancellationToken);
        return await membership.ReadPageAsync(verifiedProfileId, afterWorkspaceId, cancellationToken);
    }

    public async Task EnsureAllowedAsync(int verifiedProfileId, IReadOnlyCollection<int> workspaceIds,
        CancellationToken cancellationToken)
    {
        await EnsureCurrentEligibilityAsync(verifiedProfileId, workspaceIds, cancellationToken);

        foreach (var workspaceId in workspaceIds)
        {
            var session = await workspaceAccess.GetWorkspaceAsync(workspaceId, cancellationToken);
            if (session.UserProfileId != verifiedProfileId)
            {
                throw new DelegatedAccessDeniedException();
            }
        }
    }

    private async Task EnsureCurrentEligibilityAsync(int verifiedProfileId, IReadOnlyCollection<int> workspaceIds,
        CancellationToken cancellationToken)
    {
        if (verifiedProfileId <= 0 || workspaceIds.Count is 0 or > 100 ||
            workspaceIds.Any(id => id <= 0) || workspaceIds.Distinct().Count() != workspaceIds.Count)
        {
            throw new DelegatedAccessDeniedException();
        }

        await environment.EnsureAllowedAsync(verifiedProfileId, cancellationToken);
        var accessible = await membership.ReadAccessibleActiveAsync(verifiedProfileId, workspaceIds, cancellationToken);
        if (!accessible.Select(item => item.Id).ToHashSet().SetEquals(workspaceIds))
        {
            throw new DelegatedAccessDeniedException();
        }
    }
}
