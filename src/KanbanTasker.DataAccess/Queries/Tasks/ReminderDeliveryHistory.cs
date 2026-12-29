using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

// An accepted receipt from an earlier lease or retry is still evidence of acceptance.
// Keep only one relevant receipt per job, without loading provider messages or addresses.
public sealed record ReminderDeliveryHistory(long JobId, string Outcome, string ErrorCode, DateTime CreatedAt)
{
    public static Task<ReminderDeliveryHistory?> ForJobAsync(KanbanDbContext db, long id, CancellationToken ct) =>
        ForJobs(db, [id]).SingleOrDefaultAsync(ct);

    internal static IQueryable<ReminderDeliveryHistory> ForJobs(KanbanDbContext db, long[] ids) =>
        db.NotificationDeliveryAttempts.AsNoTracking()
            .Where(receipt => receipt.TaskReminderJobId != null && ids.Contains(receipt.TaskReminderJobId.Value))
            .GroupBy(receipt => receipt.TaskReminderJobId!.Value)
            .Select(group => group
                .OrderByDescending(receipt => receipt.Outcome == "delivered")
                .ThenByDescending(receipt => receipt.Outcome == "permanent_failure" ||
                    receipt.Outcome == "transient_failure" || receipt.Outcome == "rejected")
                .ThenByDescending(receipt => receipt.Outcome == "skipped")
                .ThenByDescending(receipt => receipt.Id)
                .Select(receipt => new ReminderDeliveryHistory(receipt.TaskReminderJobId!.Value,
                    receipt.Outcome, receipt.ErrorCode, receipt.CreatedAt))
                .First());
}
