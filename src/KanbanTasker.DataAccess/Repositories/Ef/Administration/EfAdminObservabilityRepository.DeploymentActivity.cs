using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfAdminObservabilityRepository
{
    public async Task<AdminDeploymentActivityDto> DeploymentActivityAsync(
        int reminderGrace, int exportGrace, int cleanupGrace, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow();
        var accounts = await CountUsersAsync(db, "LastSeenAt", now.AddMinutes(-30), now, ct);
        var upcoming = new AdminReadSql(db, "TaskReminderJobs", "NotifyAt", false);
        var notify = upcoming.Time("NotifyAt", false);
        upcoming.Where($"\"Status\" = 'scheduled'{ActiveWorkspace("reminders")}");
        upcoming.Where($"{notify} > {upcoming.DateParameter(now, false)} AND {notify} <= {upcoming.DateParameter(now.AddHours(2), false)}");
        var nextHour = upcoming.DateParameter(now.AddHours(1), false);
        var windows = await upcoming.AggregateAsync<ReminderWindows>(
            $"COUNT(CASE WHEN {notify} <= {nextHour} THEN 1 END) AS \"OneHour\", COUNT(*) AS \"TwoHours\"", ct);

        var queues = new[]
        {
            await ReadBacklogAsync(db, "TaskReminderJobs", "reminders", now, reminderGrace, ct),
            await ReadBacklogAsync(db, "WorkspaceExportJobs", "exports", now, exportGrace, ct),
            await ReadBacklogAsync(db, "AttachmentBlobDeletionJobs", "attachment-cleanup", now, cleanupGrace, ct)
        };
        return new(now, accounts, windows.OneHour, windows.TwoHours,
            queues.Sum(q => q.Processing), queues.Sum(q => q.Overdue), queues.Max(q => q.OldestSeconds));
    }

    private static Task<QueueBacklog> ReadBacklogAsync(KanbanDbContext db, string table, string kind,
        DateTimeOffset now, int grace, CancellationToken ct)
    {
        var query = new AdminReadSql(db, table, "CreatedAt");
        var offset = kind == "exports";
        var current = query.DateParameter(now, offset);
        var overdue = OverduePredicate(query, kind, query.DateParameter(now.AddSeconds(-grace), offset));
        var processing = $"\"Status\" = 'processing' AND {query.Time("LockedUntil", offset)} >= {current}";
        query.Where($"(({overdue}) OR ({processing})){ActiveWorkspace(kind)}");

        var next = query.Time("NextAttemptAt", offset);
        var notify = query.Time("NotifyAt", false);
        var eligibleAt = kind == "reminders" ? $"CASE WHEN {notify} > {next} THEN {notify} ELSE {next} END" : next;
        var oldest = $"MIN(CASE WHEN {overdue} THEN {eligibleAt} END)";
        var age = db.Database.IsSqlite()
            ? $"unixepoch({current}) - unixepoch({oldest})"
            : db.Database.IsSqlServer()
                ? $"DATEDIFF_BIG(second, {oldest}, {current})"
                : $"CAST(FLOOR(EXTRACT(EPOCH FROM ({current} - {oldest}))) AS bigint)";
        return query.AggregateAsync<QueueBacklog>(
            $"COUNT(CASE WHEN {processing} THEN 1 END) AS \"Processing\", " +
            $"COUNT(CASE WHEN {overdue} THEN 1 END) AS \"Overdue\", {age} AS \"OldestSeconds\"", ct);
    }

    private sealed class ReminderWindows
    {
        public int OneHour { get; set; }
        public int TwoHours { get; set; }
    }

    private sealed class QueueBacklog
    {
        public int Processing { get; set; }
        public int Overdue { get; set; }
        public long? OldestSeconds { get; set; }
    }
}
