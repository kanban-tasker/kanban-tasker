using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfAccountDeletionProfileReader(IDbContextFactory<KanbanDbContext> factory) : IAccountDeletionProfileReader
{
    public async Task<AccountDeletionProfileSnapshot?> FindAsync(int? authenticatedProfileId, string provider,
        string subject, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var profile = await db.UserProfiles.AsNoTracking().Where(item => authenticatedProfileId.HasValue
                ? item.Id == authenticatedProfileId.Value : item.Provider == provider && item.SubjectId == subject)
            .Select(item => new { item.Id, item.Email, item.DisplayName }).SingleOrDefaultAsync(cancellationToken);
        if (profile is null) return null;
        var identities = await db.UserIdentities.AsNoTracking()
            .Where(identity => identity.UserProfileId == profile.Id && identity.Provider == "apple")
            .Select(identity => new AccountDeletionAppleIdentity(identity.Issuer, identity.Subject))
            .ToListAsync(cancellationToken);
        return new(profile.Id, profile.Email, profile.DisplayName, identities);
    }
}
