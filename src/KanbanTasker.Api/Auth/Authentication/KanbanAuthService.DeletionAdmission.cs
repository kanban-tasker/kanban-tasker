using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Queries;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Api.Auth;

public sealed partial class KanbanAuthService
{
    private static async Task<ResolvedIdentityContext> ResolveExistingIdentityAsync(
        KanbanDbContext db, VerifiedProviderIdentity identity, int accountId, CancellationToken cancellationToken)
    {
        await using var transaction = await ProfileMutationLock.BeginAsync(db, accountId, cancellationToken);
        db.ChangeTracker.Clear();
        var linked = await FindUserIdentityAsync(db, identity, cancellationToken);
        if (linked?.UserProfile is not { } user || linked.UserProfileId != accountId)
            throw new UnauthorizedAccessException("The sign-in identity is no longer linked to this account.");

        // Existing linked sign-in remains available for deletion recovery. Do not
        // change the frozen profile or identity set after deletion admission.
        if (user.DeletionRequestedAt is null)
        {
            UpdateProfile(user, identity);
            SeedBillingContactIfMissing(user, identity);
            UpdateIdentity(linked, identity);
            await db.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return new(ToUserDto(user, linked.Id), linked.Id);
    }

    internal static async Task RequireSessionIdentityAsync(
        KanbanDbContext db, int accountId, int? identityId, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Session issuance requires a profile-locked transaction.");
        if (identityId.HasValue && !await db.UserIdentities.AnyAsync(identity =>
                identity.Id == identityId && identity.UserProfileId == accountId, cancellationToken))
            throw new UnauthorizedAccessException("The sign-in identity is no longer linked to this account.");
    }
}
