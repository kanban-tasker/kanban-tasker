using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfAccountDeletionOutcomeReader(IDbContextFactory<KanbanDbContext> factory) : IAccountDeletionOutcomeReader
{
    public async Task<IReadOnlyList<string>> ReadWarningCodesAsync(int accountId, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await db.DeletedUserProfileWarnings.AsNoTracking()
            .Where(warning => warning.DeletedUserProfile!.UserProfileId == accountId)
            .OrderBy(warning => warning.Code).Select(warning => warning.Code).Distinct().Take(20)
            .ToArrayAsync(cancellationToken);
    }
}
