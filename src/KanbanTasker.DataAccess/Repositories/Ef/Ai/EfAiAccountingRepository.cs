using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfAiAccountingRepository(IDbContextFactory<KanbanDbContext> factory)
{
    public async Task<IReadOnlyList<long>> PrepareRecoveryBatchAsync(CancellationToken cancellationToken)
    {
        await using var db = await OpenAsync(cancellationToken);
        await AiAccountingRetention.CleanupAsync(db, 100, cancellationToken);
        await AiDirectChatRetention.CleanupAsync(db, 100, cancellationToken);
        var exhausted = await AiAccountingOwnership.Exhaustible(db).OrderBy(item => item.Id)
            .Select(item => item.Id).Take(100).ToListAsync(cancellationToken);
        foreach (var id in exhausted) await AiAccountingOwnership.ExhaustAsync(db, id, cancellationToken);
        return await AiAccountingOwnership.Due(db).OrderBy(item => item.Id)
            .Select(item => item.Id).Take(25).ToListAsync(cancellationToken);
    }

    public async Task<bool> TryClaimAsync(long id, string token, CancellationToken cancellationToken)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await AiAccountingOwnership.ClaimAsync(db, id, token, cancellationToken) == 1;
    }

    public async Task<bool> RenewAsync(long id, string token, CancellationToken cancellationToken)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await AiAccountingOwnership.RenewAsync(db, id, token, cancellationToken) == 1;
    }

    public async Task<AiAccountingSnapshot?> ReadOwnedAsync(long id, string token, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var row = await AiAccountingOwnership.Owned(db, id, token).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : Snapshot(row);
    }

    public async Task<AiAccountingSnapshot?> FindForExchangeAsync(long exchangeId, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var row = await db.AiAccountingOperations.AsNoTracking().SingleOrDefaultAsync(item => item.ExchangeId == exchangeId, cancellationToken);
        return row is null ? null : Snapshot(row);
    }

    public async Task DeferAsync(long id, string token, CancellationToken cancellationToken)
    {
        await using var db = await OpenAsync(cancellationToken);
        await AiAccountingOwnership.DeferAsync(db, id, token, 30, "ai_accounting_retry_pending", cancellationToken);
    }

    private async Task<KanbanDbContext> OpenAsync(CancellationToken cancellationToken)
    {
        var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        return db;
    }

    private static AiAccountingSnapshot Snapshot(AiAccountingOperationEntity row) => new(row.Id,
        row.ExchangeId, row.ConversationId, row.UserProfileId, row.WorkspaceId, row.Status,
        row.ReservationRequestJson, row.ReservationJson, row.CommitRequestJson);

    // The callback is private EF plumbing, never an application-facing persistence operation.
    private async Task WriteOwnedAsync(long id, string token,
        Func<KanbanDbContext, AiAccountingOperationEntity, CancellationToken, Task> mutation,
        bool terminal, CancellationToken cancellationToken)
    {
        await using var db = await OpenAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await RequireOwnershipAsync(db, id, token, cancellationToken);
        var operation = await db.AiAccountingOperations.SingleAsync(item => item.Id == id, cancellationToken);
        await mutation(db, operation, cancellationToken);
        operation.UpdatedAt = await DatabaseClock.GetUtcNowAsync(db, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await RequireOwnershipAsync(db, id, token, cancellationToken);
        if (terminal)
        {
            AiAccountingRetention.MinimizeResolved(operation);
            operation.AttemptToken = string.Empty;
            operation.LockedUntil = null;
            operation.CompletedAt = operation.UpdatedAt;
            await db.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task RequireOwnershipAsync(KanbanDbContext db, long id, string token, CancellationToken cancellationToken)
    {
        if (await AiAccountingOwnership.LockAsync(db, id, token, cancellationToken) != 1)
            throw new AiAccountingOwnershipException();
    }
}
