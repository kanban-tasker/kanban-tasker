using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

public static class AttachmentUsageQueries
{
    public static Task<long> ReadInstallationBytesAsync(KanbanDbContext db, CancellationToken ct) =>
        db.Attachments.Where(x => x.DeletedAt == null && (x.UploadStatus == "active" || x.UploadStatus == "pending"))
            .SumAsync(x => x.SizeBytes, ct);

    public static async Task<AttachmentMetadataUsage> ReadAsync(KanbanDbContext db, int userProfileId, CancellationToken ct)
    {
        var rows = await db.Attachments.AsNoTracking()
            .Where(x => x.UploadedByUserProfileId == userProfileId && x.DeletedAt == null &&
                (x.UploadStatus == "active" || x.UploadStatus == "pending"))
            .GroupBy(x => x.UploadStatus)
            .Select(group => new { Status = group.Key, Bytes = group.Sum(x => x.SizeBytes) })
            .ToListAsync(ct);
        return new(rows.FirstOrDefault(x => x.Status == "active")?.Bytes ?? 0,
            rows.FirstOrDefault(x => x.Status == "pending")?.Bytes ?? 0);
    }
}

public sealed record AttachmentMetadataUsage(long UsedBytes, long ReservedBytes);
