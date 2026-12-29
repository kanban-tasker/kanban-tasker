using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

public static class BillingCacheGenerationWrites
{
    /// <summary>Stage invalidation alongside accepted inbox effects under the account's mutation lock.</summary>
    public static async Task<BillingCacheGenerationEntity> StageAsync(
        KanbanDbContext db, int userProfileId, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Billing invalidation must be staged in an account-locked transaction.");
        }

        var state = await db.BillingCacheGenerations.SingleOrDefaultAsync(
            row => row.UserProfileId == userProfileId, cancellationToken);
        if (state is null)
        {
            state = new BillingCacheGenerationEntity { UserProfileId = userProfileId };
            db.BillingCacheGenerations.Add(state);
        }

        state.Generation = Guid.NewGuid();
        return state;
    }
}
