using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfScheduleProjectionRepository
{
    private static async Task MakeAccountRoomAsync(KanbanDbContext db, int accountId, int maximum,
        DateTime now, CancellationToken cancellationToken)
    {
        // The caller holds the profile and shared budget locks, in that order.
        // Completed projections are replaceable caches, not an allowance for only
        // three distinct calendar/filter views during the retention period.
        var account = db.ScheduleProjections.Where(row => row.UserProfileId == accountId);
        var count = await account.CountAsync(cancellationToken);
        if (count < maximum) return;

        var required = count - maximum + 1;
        var candidates = await account
            .Where(row => row.ExpiresAt <= now || row.Status == "ready" || row.Status == "failed")
            .OrderBy(row => row.ExpiresAt > now)
            .ThenBy(row => row.UpdatedAt)
            .ThenBy(row => row.Id)
            .Take(Math.Min(required, 100))
            .Select(row => row.Id)
            .ToListAsync(cancellationToken);
        if (candidates.Count != required)
            throw Error("paging_projection_capacity", "Calendar preparation capacity is temporarily unavailable.");

        // Provider-specific deletion triggers release occurrence/facet/pending budgets.
        // Never evict an unexpired queued/processing attempt to admit another request.
        await account.Where(row => candidates.Contains(row.Id) &&
                (row.ExpiresAt <= now || row.Status == "ready" || row.Status == "failed"))
            .ExecuteDeleteAsync(cancellationToken);
    }
}
