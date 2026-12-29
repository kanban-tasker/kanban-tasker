using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

public static class UserActivityWrites
{
    public static async Task AdvanceAsync(KanbanDbContext db, int userProfileId, DateTimeOffset observedAt,
        CancellationToken cancellationToken, string? platform = null)
    {
        var previous = await db.UserProfiles.AsNoTracking()
            .Where(user => user.Id == userProfileId)
            .Select(user => (DateTimeOffset?)user.LastSeenAt)
            .SingleOrDefaultAsync(cancellationToken);
        if (previous is null || previous >= observedAt)
        {
            return;
        }

        // Equality-CAS works with SQLite's DateTimeOffset representation as well
        // as both hosted providers. A delayed writer cannot move activity backwards.
        // Losing this disposable update needs no retry: the competing write advanced it.
        await db.UserProfiles.Where(user => user.Id == userProfileId && user.LastSeenAt == previous.Value)
            .ExecuteUpdateAsync(update => update
                .SetProperty(user => user.LastSeenAt, observedAt)
                .SetProperty(user => user.LastActivePlatform, user => platform ?? user.LastActivePlatform), cancellationToken);
    }
}
