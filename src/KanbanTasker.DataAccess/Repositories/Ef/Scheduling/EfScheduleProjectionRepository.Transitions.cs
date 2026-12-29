using System.Text.Json;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfScheduleProjectionRepository
{
    public async Task<bool> AppendAsync(ScheduleProjectionWork work, int lastTaskId, int processedTaskCount,
        IReadOnlyList<ScheduleProjectedOccurrence> occurrences, ScheduleProjectionLimits limits, CancellationToken cancellationToken)
    {
        if (lastTaskId <= work.LastTaskId || processedTaskCount < 1)
            throw new ArgumentOutOfRangeException(nameof(lastTaskId));

        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, work.State.AccountId, cancellationToken);
        await LockBudgetAsync(db, cancellationToken);
        var entity = await Owned(db, work.State.Id, work.AttemptToken).SingleOrDefaultAsync(cancellationToken);
        if (entity is null || entity.LastTaskId != work.LastTaskId) return false;
        await RequireVersionAsync(db, entity, cancellationToken);
        var budget = await db.ScheduleProjectionBudgets.AsNoTracking().SingleAsync(cancellationToken);
        var accountCount = await db.ScheduleProjections.Where(row => row.UserProfileId == work.State.AccountId)
            .SumAsync(row => row.ItemCount, cancellationToken);
        if (entity.ItemCount + occurrences.Count > limits.MaximumProjectionOccurrences ||
            accountCount + occurrences.Count > limits.MaximumAccountOccurrences ||
            budget.OccurrenceCount + occurrences.Count > limits.MaximumRetainedOccurrences)
            throw Error("paging_projection_limit", "This calendar projection exceeds its configured storage budget. Narrow the date window or filters.");

        var ordinal = entity.ItemCount;
        foreach (var projected in occurrences)
        {
            var occurrence = projected.Occurrence;
            db.ScheduleProjectionOccurrences.Add(new ScheduleProjectionOccurrenceEntity
            {
                ProjectionId = entity.Id,
                Ordinal = ++ordinal,
                StartsAtTicks = occurrence.StartsAt.UtcTicks,
                EndsAtTicks = occurrence.CalendarEndUtcTicks(),
                PriorityRank = projected.PriorityRank,
                WorkspaceName = occurrence.WorkspaceName,
                BoardName = occurrence.BoardName,
                Title = occurrence.Title,
                PayloadJson = JsonSerializer.Serialize(occurrence)
            });
        }

        var addedFacets = await AppendFacetsAsync(db, entity, occurrences, limits, budget.FacetCount, cancellationToken);

        // The ownership predicate is repeated in the update. A lease that expires while
        // this transaction is inserting rows must not be able to advance durable progress.
        if (await Owned(db, entity.Id, work.AttemptToken).Where(row => row.LastTaskId == work.LastTaskId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(row => row.LastTaskId, lastTaskId)
                    .SetProperty(row => row.ProcessedTaskCount, row => row.ProcessedTaskCount + processedTaskCount)
                    .SetProperty(row => row.ItemCount, row => row.ItemCount + occurrences.Count)
                    .SetProperty(row => row.FacetCount, row => row.FacetCount + addedFacets)
                    .SetProperty(row => row.UpdatedAt, row => DateTime.UtcNow), cancellationToken) != 1)
            return false;
        await db.ScheduleProjectionBudgets.ExecuteUpdateAsync(setters => setters
            .SetProperty(row => row.OccurrenceCount, row => row.OccurrenceCount + occurrences.Count)
            .SetProperty(row => row.FacetCount, row => row.FacetCount + addedFacets), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await RequireVersionAsync(db, entity, cancellationToken);
        if (!await Owned(db, entity.Id, work.AttemptToken).AnyAsync(cancellationToken)) return false;
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public Task<bool> CompleteAsync(ScheduleProjectionWork work, int retentionMinutes, CancellationToken cancellationToken) =>
        FinishAsync(work, "ready", string.Empty, retentionMinutes, cancellationToken);

    public Task<bool> FailAsync(ScheduleProjectionWork work, string errorCode, CancellationToken cancellationToken) =>
        FinishAsync(work, "failed", errorCode, null, cancellationToken);

    private async Task<bool> FinishAsync(ScheduleProjectionWork work, string status, string errorCode, int? retentionMinutes, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, work.State.AccountId, cancellationToken);
        await LockBudgetAsync(db, cancellationToken);
        var entity = await Owned(db, work.State.Id, work.AttemptToken).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (entity is null) return false;
        if (status == "ready") await RequireVersionAsync(db, entity, cancellationToken);
        var now = await DatabaseClock.GetUtcNowAsync(db, cancellationToken);
        var expiry = retentionMinutes.HasValue ? now.AddMinutes(retentionMinutes.Value) : entity.ExpiresAt;
        if (await Owned(db, entity.Id, work.AttemptToken).ExecuteUpdateAsync(setters => setters
                .SetProperty(row => row.Status, status)
                .SetProperty(row => row.ErrorCode, errorCode)
                .SetProperty(row => row.ExpiresAt, expiry)
                .SetProperty(row => row.LockedBy, string.Empty)
                .SetProperty(row => row.LockedUntil, (DateTime?)null)
                .SetProperty(row => row.UpdatedAt, row => DateTime.UtcNow), cancellationToken) != 1)
            return false;
        await db.ScheduleProjectionBudgets.ExecuteUpdateAsync(setters => setters
            .SetProperty(row => row.PendingCount, row => row.PendingCount - 1), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<int> CleanupExpiredAsync(int limit, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var candidates = await db.ScheduleProjections.AsNoTracking().Where(row => row.ExpiresAt <= DateTime.UtcNow)
            .OrderBy(row => row.ExpiresAt).Take(Math.Clamp(limit, 1, 100))
            .Select(row => new { row.Id, row.UserProfileId }).ToListAsync(cancellationToken);
        var removed = 0;
        foreach (var candidate in candidates)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            if (!await ProfileMutationLock.AcquireAsync(db, candidate.UserProfileId, cancellationToken)) continue;
            await LockBudgetAsync(db, cancellationToken);
            removed += await db.ScheduleProjections.Where(row => row.Id == candidate.Id && row.ExpiresAt <= DateTime.UtcNow)
                .ExecuteDeleteAsync(cancellationToken);
            // The deletion trigger releases both budgets, including account-deletion cascades.
            await transaction.CommitAsync(cancellationToken);
        }

        return removed;
    }
}
