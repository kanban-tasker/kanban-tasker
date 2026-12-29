using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

public static class FeedbackSubmissionQueries
{
    public static Task<int> CountSinceAsync(
        KanbanDbContext db,
        int userProfileId,
        DateTimeOffset since,
        CancellationToken cancellationToken)
    {
        if (db.Database.IsSqlite())
        {
            // SQLite cannot translate DateTimeOffset comparisons in LINQ. Keep
            // the filter/count in SQL rather than loading the user's entire history.
            return db.Database.SqlQuery<int>($"""
                SELECT COUNT(*) AS Value FROM "UserFeedback"
                WHERE "UserProfileId" = {userProfileId}
                  AND julianday("CreatedAt") >= julianday({since})
                """).SingleAsync(cancellationToken);
        }

        return db.UserFeedback.AsNoTracking()
            .CountAsync(feedback => feedback.UserProfileId == userProfileId && feedback.CreatedAt >= since, cancellationToken);
    }
}
