using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfListItemConversionReceiptRetention(IDbContextFactory<KanbanDbContext> factory)
    : IListItemConversionReceiptRetention
{
    public async Task<int> PurgeExpiredAsync(CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var now = await DatabaseClock.GetUtcNowAsync(db, cancellationToken);
        var expired = await db.ListItemConversionReceipts.Where(receipt => receipt.ExpiresAt <= now)
            .OrderBy(receipt => receipt.ExpiresAt).ThenBy(receipt => receipt.UserProfileId).ThenBy(receipt => receipt.OperationId)
            .Take(100).Select(receipt => new { receipt.UserProfileId, receipt.OperationId }).ToListAsync(cancellationToken);
        var deleted = 0;
        foreach (var receipt in expired)
            deleted += await db.ListItemConversionReceipts.Where(candidate => candidate.UserProfileId == receipt.UserProfileId &&
                candidate.OperationId == receipt.OperationId && candidate.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken);
        return deleted;
    }
}
