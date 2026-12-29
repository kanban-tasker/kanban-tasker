using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

public static class AttachmentUploadQueries
{
    public static IQueryable<TaskAttachmentEntity> Expired(KanbanDbContext db) =>
        db.Database.IsSqlite()
            ? db.Attachments.FromSqlRaw("""
                SELECT * FROM "TaskAttachments"
                WHERE "DeletedAt" IS NULL AND "UploadStatus" = 'pending'
                    AND julianday("UploadExpiresAt") <= julianday('now')
                """)
            : db.Attachments.Where(item => item.DeletedAt == null && item.UploadStatus == "pending"
                && item.UploadExpiresAt != null && item.UploadExpiresAt <= DateTimeOffset.UtcNow);
}
