using KanbanTasker.Application.Account;
using KanbanTasker.Application.Billing;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Queries;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Application.Workspaces;

internal sealed record WorkspaceCreationAdmission(WorkspaceCreationPolicy Policy, Guid AccountGeneration)
{
    public static async Task<Guid> ReadGenerationAsync(KanbanDbContext db, int profileId, CancellationToken cancellationToken)
    {
        var state = await db.UserProfiles.Where(profile => profile.Id == profileId)
            .Select(profile => new
            {
                profile.DeletionRequestedAt,
                Pending = db.BillingCacheMutations.Any(row => row.UserProfileId == profile.Id),
                Generation = db.BillingCacheGenerations.Where(row => row.UserProfileId == profile.Id)
                    .Select(row => row.Generation).FirstOrDefault()
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (state is null)
            throw new WorkspaceException(WorkspaceException.UserProfileNotFound, "The authenticated Kanban user profile no longer exists.");
        if (state.DeletionRequestedAt != null) throw new AccountDeletionPendingException();
        if (state.Pending) throw PolicyUnavailable();
        return state.Generation;
    }

    public async Task EnsureAllowedAsync(KanbanDbContext db, int profileId, CancellationToken cancellationToken)
    {
        // The caller holds the profile lock through both the active count and the insert.
        // Usage-only refreshes leave the account generation unchanged.
        if (await ReadGenerationAsync(db, profileId, cancellationToken) != AccountGeneration)
            throw PolicyUnavailable();

        var active = await PlanUsageQueries.ActiveWorkspaces(db, profileId).CountAsync(cancellationToken);
        Policy.EnsureCreationAllowed(active);
    }

    private static BillingFeatureDeniedException PolicyUnavailable() =>
        new("workspace_access", "Billing access is changing. Try again shortly.", "unavailable");
}
