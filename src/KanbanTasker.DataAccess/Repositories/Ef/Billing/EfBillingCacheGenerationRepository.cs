using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfBillingCacheGenerationRepository(IDbContextFactory<KanbanDbContext> factory) : IBillingCacheGenerationRepository
{
    public async Task<Guid?> ReadAsync(int userProfileId, CancellationToken cancellationToken) =>
        (await ReadStampAsync(userProfileId, cancellationToken))?.Account;

    public async Task<BillingCacheStamp?> ReadStampAsync(int userProfileId, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        await using var db = await factory.CreateDbContextAsync(deadline.Token);
        db.Database.SetCommandTimeout(5);

        // One statement distinguishes a deleted account from a still-existing
        // account that has not received its first Billing invalidation.
        var result = await db.UserProfiles.AsNoTracking()
            .Where(profile => profile.Id == userProfileId)
            .Select(profile => new
            {
                BypassCache = db.BillingCacheMutations.Any(mutation => mutation.UserProfileId == profile.Id),
                Generation = db.BillingCacheGenerations
                    .Where(state => state.UserProfileId == profile.Id)
                    .Select(state => state.Generation).FirstOrDefault(),
                UsageGeneration = db.BillingCacheGenerations
                    .Where(state => state.UserProfileId == profile.Id)
                    .Select(state => state.UsageGeneration).FirstOrDefault()
            })
            .SingleOrDefaultAsync(deadline.Token);

        return result is null ? null : new BillingCacheStamp(result.Generation, result.UsageGeneration, result.BypassCache);
    }

    public async Task InvalidateUsageAsync(int userProfileId, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        await using var db = await factory.CreateDbContextAsync(deadline.Token);
        db.Database.SetCommandTimeout(5);
        if (db.Database.IsNpgsql())
        {
            await InvalidatePostgresUsageAsync(db, userProfileId, deadline.Token);
            return;
        }

        await using var transaction = await ProfileMutationLock.BeginAsync(db, userProfileId, deadline.Token);
        var state = await db.BillingCacheGenerations.SingleOrDefaultAsync(
            row => row.UserProfileId == userProfileId, deadline.Token);
        if (state is null)
        {
            state = new BillingCacheGenerationEntity { UserProfileId = userProfileId };
            db.BillingCacheGenerations.Add(state);
        }

        // Do not invalidate the entitlement refill that owns this refresh.
        state.UsageGeneration = Guid.NewGuid();
        await db.SaveChangesAsync(deadline.Token);
        await transaction.CommitAsync(deadline.Token);
    }

    private static async Task InvalidatePostgresUsageAsync(
        KanbanDbContext db, int userProfileId, CancellationToken cancellationToken)
    {
        // Same profile row lock and lock order as ProfileMutationLock. PostgreSQL
        // holds it through this statement's commit. If a receipt changed the
        // account while we waited, ON CONFLICT updates only the usage stamp.
        var affected = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "BillingCacheGenerations" ("UserProfileId", "Generation", "UsageGeneration")
            SELECT "Id", {Guid.Empty}, {Guid.NewGuid()}
            FROM "UserProfiles" WHERE "Id" = {userProfileId} FOR UPDATE
            ON CONFLICT ("UserProfileId") DO UPDATE
                SET "UsageGeneration" = EXCLUDED."UsageGeneration"
            """, cancellationToken);
        if (affected != 1)
            throw new UnauthorizedAccessException("The authenticated Kanban user profile no longer exists.");
    }
}
