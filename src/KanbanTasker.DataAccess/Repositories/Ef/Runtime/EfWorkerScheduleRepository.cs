using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfWorkerScheduleRepository(IDbContextFactory<KanbanDbContext> factory) : IWorkerScheduleRepository
{
    private const int LeaseSeconds = 120;

    public async Task<WorkerSweepAttempt?> TryClaimAsync(WorkerSweep sweep, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(sweep)) throw new ArgumentOutOfRangeException(nameof(sweep));
        var name = sweep.ToString();
        var token = Guid.NewGuid();
        var occurrence = Guid.NewGuid();
        await using var db = await OpenAsync(cancellationToken);
        var changed = await db.Set<WorkerScheduleEntity>()
            .Where(row => row.Name == name && row.WorkflowVersion == 1
                && (row.Status == "idle" || row.Status == "running")
                && row.NextRunAt <= DateTime.UtcNow && row.LeaseExpiresAt <= DateTime.UtcNow)
            .ExecuteUpdateAsync(update => update
                .SetProperty(row => row.OccurrenceId, row => row.Status == "idle" ? occurrence : row.OccurrenceId)
                .SetProperty(row => row.AttemptToken, token)
                .SetProperty(row => row.Status, "running")
                .SetProperty(row => row.LeaseExpiresAt, row => DateTime.UtcNow.AddSeconds(LeaseSeconds)), cancellationToken);
        if (changed != 1) return null;

        var claimed = await db.Set<WorkerScheduleEntity>().AsNoTracking()
            .Where(row => row.Name == name && row.AttemptToken == token && row.LeaseExpiresAt > DateTime.UtcNow)
            .Select(row => new { row.OccurrenceId }).SingleOrDefaultAsync(cancellationToken);
        return claimed is null ? null : new(sweep, claimed.OccurrenceId, token);
    }

    public async Task<bool> RenewAsync(WorkerSweepAttempt attempt, CancellationToken cancellationToken)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await Owned(db, attempt).ExecuteUpdateAsync(update => update
            .SetProperty(row => row.LeaseExpiresAt, row => DateTime.UtcNow.AddSeconds(LeaseSeconds)), cancellationToken) == 1;
    }

    public async Task<bool> CompleteAsync(WorkerSweepAttempt attempt, TimeSpan interval, CancellationToken cancellationToken)
    {
        var seconds = RequireInterval(interval);
        await using var db = await OpenAsync(cancellationToken);
        return await Owned(db, attempt).ExecuteUpdateAsync(update => update
            .SetProperty(row => row.Status, "idle")
            .SetProperty(row => row.AttemptToken, Guid.Empty)
            .SetProperty(row => row.LeaseExpiresAt, row => DateTime.UtcNow)
            .SetProperty(row => row.NextRunAt, row => DateTime.UtcNow.AddSeconds(seconds))
            .SetProperty(row => row.LastCompletedAt, row => DateTime.UtcNow), cancellationToken) == 1;
    }

    public async Task<bool> DeferAsync(WorkerSweepAttempt attempt, TimeSpan delay, CancellationToken cancellationToken)
    {
        var seconds = RequireInterval(delay);
        await using var db = await OpenAsync(cancellationToken);
        // Preserve occurrence identity across failure/takeover; only a completed occurrence advances it.
        return await Owned(db, attempt).ExecuteUpdateAsync(update => update
            .SetProperty(row => row.AttemptToken, Guid.Empty)
            .SetProperty(row => row.LeaseExpiresAt, row => DateTime.UtcNow)
            .SetProperty(row => row.NextRunAt, row => DateTime.UtcNow.AddSeconds(seconds)), cancellationToken) == 1;
    }

    private static IQueryable<WorkerScheduleEntity> Owned(KanbanDbContext db, WorkerSweepAttempt attempt) =>
        db.Set<WorkerScheduleEntity>().Where(row => row.Name == attempt.Sweep.ToString() && row.WorkflowVersion == 1
            && row.Status == "running" && row.OccurrenceId == attempt.OccurrenceId
            && row.AttemptToken == attempt.AttemptToken && row.LeaseExpiresAt > DateTime.UtcNow);

    private async Task<KanbanDbContext> OpenAsync(CancellationToken cancellationToken)
    {
        var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        return db;
    }

    private static int RequireInterval(TimeSpan interval)
    {
        if (interval < TimeSpan.FromSeconds(1) || interval > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(nameof(interval));
        return checked((int)Math.Ceiling(interval.TotalSeconds));
    }
}
