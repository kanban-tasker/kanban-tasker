using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfAdminObservabilityRepository
{
    public async Task<AdminOperationsSummaryDto> OperationsSummaryAsync(
        int reminderGrace,
        int exportGrace,
        int cleanupGrace,
        CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow();
        var jobs = new List<AdminJobAttentionDto>();
        var sources = new[]
        {
            (Kind: "reminders", Table: "TaskReminderJobs", Grace: reminderGrace),
            (Kind: "exports", Table: "WorkspaceExportJobs", Grace: exportGrace),
            (Kind: "attachment-cleanup", Table: "AttachmentBlobDeletionJobs", Grace: cleanupGrace)
        };

        foreach (var source in sources)
        {
            var query = new AdminReadSql(db, source.Table, "CreatedAt");
            ApplyAttention(query, source.Kind, now, source.Grace);
            var counts = await query.CountByStatusAsync(ct);
            jobs.Add(new AdminJobAttentionDto(
                source.Kind,
                // Attention includes legacy 'delivered' rows only when receipts prove rejection.
                counts.Where(x => x.Status == "failed" || source.Kind == "reminders" && x.Status == "delivered").Sum(x => x.Count),
                counts.Where(x => x.Status is "scheduled" or "queued").Sum(x => x.Count),
                counts.Where(x => x.Status == "processing").Sum(x => x.Count)));
        }

        var push = new AdminReadSql(db, "NotificationDeliveryAttempts", "CreatedAt", false);
        var from = now.AddHours(-24);
        push.Dates(new AdminReadFilter { From = from, To = now });
        ApplyAttention(push, "push-deliveries", now, 0);
        return new AdminOperationsSummaryDto(now, jobs, new(await push.CountAsync(ct), from, now));
    }
}
