using System.Security.Cryptography;
using System.Text;
using KanbanTasker.DataAccess.Entities;

namespace KanbanTasker.Application.Notifications;

public sealed partial class TaskReminderProcessor
{
    private void ObserveAttempt(TaskReminderJobEntity job, ReminderAttemptPhase phase)
    {
        try
        {
            if (observer?.IsEnabled != true || job.LockedBy.Length != 35 ||
                !job.LockedBy.StartsWith("v1:", StringComparison.Ordinal) ||
                !Guid.TryParseExact(job.LockedBy.AsSpan(3), "N", out _) || job.LockedUntil is null)
                return;

            observer.Observe(new(job.Id,
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(job.LockedBy))), phase,
                timeProvider.GetUtcNow(), new DateTimeOffset(DateTime.SpecifyKind(job.LockedUntil.Value, DateTimeKind.Utc))));
        }
        catch
        {
            // Evidence loss must not change claims, fencing, cancellation or delivery.
        }
    }
}
