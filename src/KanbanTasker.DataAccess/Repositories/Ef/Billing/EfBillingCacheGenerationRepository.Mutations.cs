using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfBillingCacheGenerationRepository
{
    public async Task<Guid> BeginMutationAsync(int userProfileId, BillingCacheMutationKind kind, CancellationToken cancellationToken, int receiptProtocolVersion = 0)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        await using var db = await factory.CreateDbContextAsync(deadline.Token);
        db.Database.SetCommandTimeout(5);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, userProfileId, deadline.Token);
        // Recovery of previously accepted accounting and deletion remains permitted.
        // New financial/contact work may not cross the account-deletion fence.
        if (kind is not (BillingCacheMutationKind.Reserve or BillingCacheMutationKind.Commit
            or BillingCacheMutationKind.Release or BillingCacheMutationKind.Deletion))
            await ProfileMutationLock.RequireActiveActorAsync(db, userProfileId, deadline.Token);
        if (await db.BillingCacheMutations.CountAsync(row => row.UserProfileId == userProfileId, deadline.Token) >= 128)
            throw new InvalidOperationException("Billing cache mutation reconciliation is required before accepting more work.");

        var mutation = new BillingCacheMutationEntity
        {
            Id = Guid.NewGuid(), UserProfileId = userProfileId, Kind = kind.ToString(),
            ReceiptProtocolVersion = receiptProtocolVersion,
            CreatedAt = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, deadline.Token))
        };
        db.BillingCacheMutations.Add(mutation);
        await AdvanceGenerationAsync(db, userProfileId, deadline.Token);
        await db.SaveChangesAsync(deadline.Token);
        await transaction.CommitAsync(deadline.Token);
        return mutation.Id;
    }

    public async Task CompleteMutationAsync(int userProfileId, Guid mutationId, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        await using var db = await factory.CreateDbContextAsync(deadline.Token);
        db.Database.SetCommandTimeout(5);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, userProfileId, deadline.Token);
        var mutation = await db.BillingCacheMutations.SingleOrDefaultAsync(
            row => row.Id == mutationId && row.UserProfileId == userProfileId, deadline.Token);
        if (mutation is not null)
        {
            db.BillingCacheMutations.Remove(mutation);
            await AdvanceGenerationAsync(db, userProfileId, deadline.Token);
            await db.SaveChangesAsync(deadline.Token);
        }
        await transaction.CommitAsync(deadline.Token);
    }

    private static async Task AdvanceGenerationAsync(KanbanDbContext db, int userProfileId, CancellationToken cancellationToken)
    {
        var state = await db.BillingCacheGenerations.SingleOrDefaultAsync(row => row.UserProfileId == userProfileId, cancellationToken);
        if (state is null)
        {
            state = new BillingCacheGenerationEntity { UserProfileId = userProfileId };
            db.BillingCacheGenerations.Add(state);
        }
        state.Generation = Guid.NewGuid();
        state.UsageGeneration = Guid.NewGuid();
    }
}
