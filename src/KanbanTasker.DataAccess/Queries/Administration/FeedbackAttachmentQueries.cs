using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

public static class FeedbackAttachmentQueries
{
    public static IQueryable<UserFeedbackAttachmentEntity> Expired(KanbanDbContext db, DateTimeOffset now) =>
        db.Database.IsSqlite()
            ? db.UserFeedbackAttachments.FromSqlInterpolated($"""
                SELECT * FROM "UserFeedbackAttachments"
                WHERE "ExpiredAt" IS NULL AND (julianday("RetentionExpiresAt") <= julianday({now})
                    OR ("UploadState" = 'pending' AND julianday("UploadExpiresAt") <= julianday({now})))
                """)
            : db.UserFeedbackAttachments.Where(item => item.ExpiredAt == null &&
                (item.RetentionExpiresAt <= now || (item.UploadState == "pending" && item.UploadExpiresAt <= now)));
}
