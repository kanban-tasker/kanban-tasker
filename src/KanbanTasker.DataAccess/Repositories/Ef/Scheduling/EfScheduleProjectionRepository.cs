using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfScheduleProjectionRepository(IDbContextFactory<KanbanDbContext> factory) : IScheduleProjectionRepository
{
    private const int CurrentWorkflowVersion = ScheduleProjectionEntity.CurrentWorkflowVersion;

    public async Task<ScheduleProjectionState> GetOrCreateAsync(int accountId, AgendaQuery query, ScheduleProjectionLimits limits, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, accountId, cancellationToken);
        await ProfileMutationLock.RequireActiveActorAsync(db, accountId, cancellationToken);
        var version = await ReadVersionAsync(db, accountId, query, cancellationToken);
        var json = JsonSerializer.Serialize(query);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"v{CurrentWorkflowVersion}:{accountId}:{version}:{json}")));
        var now = await DatabaseClock.GetUtcNowAsync(db, cancellationToken);
        var existing = await db.ScheduleProjections.SingleOrDefaultAsync(row => row.UserProfileId == accountId && row.RequestKey == key, cancellationToken);
        if (existing is not null && existing.ExpiresAt > now)
        {
            await transaction.CommitAsync(cancellationToken);
            return State(existing);
        }

        await LockBudgetAsync(db, cancellationToken);
        if (existing is not null)
        {
            db.ScheduleProjections.Remove(existing);
            await db.SaveChangesAsync(cancellationToken);
        }

        await MakeAccountRoomAsync(db, accountId, limits.MaximumAccountProjections, now, cancellationToken);
        var budget = await db.ScheduleProjectionBudgets.AsNoTracking().SingleAsync(cancellationToken);
        if (budget.PendingCount >= limits.MaximumPending)
            throw Error("paging_projection_capacity", "Calendar preparation capacity is temporarily unavailable.");

        var entity = new ScheduleProjectionEntity
        {
            Id = Guid.NewGuid(),
            UserProfileId = accountId,
            RequestKey = key,
            SourceVersion = version,
            QueryJson = json,
            WorkflowVersion = CurrentWorkflowVersion,
            CreatedAt = now,
            UpdatedAt = now,
            ExpiresAt = now.AddMinutes(limits.MaximumBuildMinutes)
        };
        db.ScheduleProjections.Add(entity);
        await db.ScheduleProjectionBudgets.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.PendingCount, row => row.PendingCount + 1), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return State(entity);
    }

    public async Task<ScheduleProjectionState?> GetStatusAsync(int accountId, Guid projectionId, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var entity = await db.ScheduleProjections.AsNoTracking().SingleOrDefaultAsync(row => row.Id == projectionId && row.UserProfileId == accountId, cancellationToken);
        if (entity is null) return null;
        if (entity.WorkflowVersion != CurrentWorkflowVersion || entity.ExpiresAt <= await DatabaseClock.GetUtcNowAsync(db, cancellationToken))
            throw Error("paging_collection_changed", "Calendar results expired. Refresh this view.");
        await RequireVersionAsync(db, entity, cancellationToken);
        return State(entity);
    }

    public async Task RequireQueryAsync(int accountId, Guid projectionId, AgendaQuery query, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var stored = await db.ScheduleProjections.AsNoTracking().Where(row => row.Id == projectionId && row.UserProfileId == accountId)
            .Select(row => row.QueryJson).SingleOrDefaultAsync(cancellationToken);
        if (stored is null) throw ProjectionChanged();
        if (stored != JsonSerializer.Serialize(query))
            throw Error("paging_cursor_invalid", "The projection does not match this request.");
    }

    public async Task<IReadOnlyList<Guid>> FindDueAsync(int limit, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await db.ScheduleProjections.AsNoTracking().Where(row => row.WorkflowVersion == CurrentWorkflowVersion && row.ExpiresAt > DateTime.UtcNow &&
                (row.Status == "queued" || (row.Status == "processing" && row.LockedUntil <= DateTime.UtcNow)))
            .OrderBy(row => row.CreatedAt).ThenBy(row => row.Id).Take(Math.Clamp(limit, 1, 100)).Select(row => row.Id).ToListAsync(cancellationToken);
    }

    public async Task<ScheduleProjectionWork?> TryClaimAsync(Guid projectionId, int leaseSeconds, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var token = Guid.NewGuid().ToString("N");
        var changed = await db.ScheduleProjections.Where(row => row.Id == projectionId && row.WorkflowVersion == CurrentWorkflowVersion && row.ExpiresAt > DateTime.UtcNow &&
                (row.Status == "queued" || (row.Status == "processing" && row.LockedUntil <= DateTime.UtcNow)))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(row => row.Status, "processing")
                .SetProperty(row => row.LockedBy, token)
                .SetProperty(row => row.LockedUntil, row => DateTime.UtcNow.AddSeconds(leaseSeconds))
                .SetProperty(row => row.UpdatedAt, row => DateTime.UtcNow)
                .SetProperty(row => row.AttemptCount, row => row.AttemptCount + 1), cancellationToken);
        if (changed != 1) return null;
        var entity = await db.ScheduleProjections.AsNoTracking().SingleAsync(row => row.Id == projectionId && row.LockedBy == token, cancellationToken);
        return new(State(entity), token, entity.AttemptCount, entity.LastTaskId, Query(entity));
    }

    public async Task<bool> RenewAsync(Guid projectionId, string attemptToken, int leaseSeconds, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await Owned(db, projectionId, attemptToken).ExecuteUpdateAsync(setters => setters
            .SetProperty(row => row.LockedUntil, row => DateTime.UtcNow.AddSeconds(leaseSeconds)), cancellationToken) == 1;
    }

    private static async Task LockBudgetAsync(KanbanDbContext db, CancellationToken cancellationToken)
    {
        if (await db.ScheduleProjectionBudgets.Where(row => row.Name == "calendar").ExecuteUpdateAsync(setters =>
                setters.SetProperty(row => row.PendingCount, row => row.PendingCount), cancellationToken) != 1)
            throw Error("paging_revision_unavailable", "Calendar preparation storage is unavailable.");
    }

    private static IQueryable<ScheduleProjectionEntity> Owned(KanbanDbContext db, Guid id, string token) =>
        db.ScheduleProjections.Where(row => row.Id == id && row.WorkflowVersion == CurrentWorkflowVersion && row.Status == "processing" &&
            row.LockedBy == token && row.LockedUntil > DateTime.UtcNow && row.ExpiresAt > DateTime.UtcNow);

    private static ScheduleProjectionState State(ScheduleProjectionEntity row) =>
        new(row.Id, row.UserProfileId, row.SourceVersion, row.Status, row.ProcessedTaskCount, row.ItemCount, row.ErrorCode, row.ExpiresAt);

    private static AgendaQuery Query(ScheduleProjectionEntity row) => JsonSerializer.Deserialize<AgendaQuery>(row.QueryJson)
        ?? throw Error("paging_projection_failed", "Calendar preparation state is invalid.");

    private static async Task RequireVersionAsync(KanbanDbContext db, ScheduleProjectionEntity row, CancellationToken cancellationToken)
    {
        // Retention can remove a completed projection without changing application data.
        // Recheck its existence after child reads so concurrent eviction cannot publish
        // an empty or partial page as a complete result.
        if (!await db.ScheduleProjections.AsNoTracking().AnyAsync(candidate =>
                candidate.Id == row.Id && candidate.UserProfileId == row.UserProfileId, cancellationToken))
            throw ProjectionChanged();
        if (await ReadVersionAsync(db, row.UserProfileId, Query(row), cancellationToken) != row.SourceVersion)
            throw Error("paging_collection_changed", "Calendar data changed. Refresh this view.");
    }

    private static Task<string> ReadVersionAsync(KanbanDbContext db, int accountId, AgendaQuery query, CancellationToken cancellationToken) =>
        WorkspaceCollectionRevisionReader.ReadAsync(db, accountId, query.Scope == AgendaScope.Current ? query.WorkspaceId : null, cancellationToken);

    private static CollectionPageException Error(string code, string message) => new(code, message);

    private static CollectionPageException ProjectionChanged() =>
        Error("paging_collection_changed", "Calendar results are no longer available. Refresh this view.");
}
