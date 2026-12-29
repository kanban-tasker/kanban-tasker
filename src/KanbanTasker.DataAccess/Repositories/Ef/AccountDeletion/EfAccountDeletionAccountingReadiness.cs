using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfAccountDeletionAccountingReadiness(IDbContextFactory<KanbanDbContext> factory)
    : IAccountDeletionAccountingReadiness
{
    public async Task<bool> IsReadyAsync(int accountId, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var accountingPending = await db.AiAccountingOperations.AsNoTracking().AnyAsync(operation => operation.UserProfileId == accountId
            && operation.Status != "completed" && operation.Status != "released", cancellationToken);
        if (accountingPending) return false;
        return !await db.BillingCacheMutations.AsNoTracking().AnyAsync(operation => operation.UserProfileId == accountId
            && operation.Kind != "Deletion", cancellationToken);
    }
}
