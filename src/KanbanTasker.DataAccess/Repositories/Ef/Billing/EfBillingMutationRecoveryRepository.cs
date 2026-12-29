using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfBillingMutationRecoveryRepository(IDbContextFactory<KanbanDbContext> factory) : IBillingMutationRecoveryRepository
{
    public async Task<IReadOnlyList<PendingBillingMutation>> ReadPendingAsync(int accountId, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await db.BillingCacheMutations.AsNoTracking().Where(row => row.UserProfileId == accountId && row.Kind != "Deletion")
            .OrderBy(row => row.Id).Take(25).Select(row => new PendingBillingMutation(row.Id, row.Kind, row.ReceiptProtocolVersion))
            .ToListAsync(cancellationToken);
    }
}
