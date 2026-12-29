using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfAccountDeletionAccessReader(IDbContextFactory<KanbanDbContext> factory) : IAccountDeletionAccessReader
{
    public async Task<bool> IsPendingAsync(int? authenticatedProfileId, string provider, string subject, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await db.UserProfiles.AsNoTracking().AnyAsync(profile => profile.DeletionRequestedAt != null
            && (authenticatedProfileId.HasValue ? profile.Id == authenticatedProfileId.Value
                : profile.Provider == provider && profile.SubjectId == subject), cancellationToken);
    }
}
