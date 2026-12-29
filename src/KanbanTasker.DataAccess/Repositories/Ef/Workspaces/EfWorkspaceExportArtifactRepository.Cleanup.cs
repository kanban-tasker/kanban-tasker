using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfWorkspaceExportArtifactRepository
{
    public async Task<IReadOnlyList<Guid>> FindCleanupDueAsync(int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(batchSize, 25);
        await using var db = await CreateAsync(cancellationToken);
        return await CleanupEligible(db).OrderBy(item => item.Id).Select(item => item.Id)
            .Take(batchSize).ToListAsync(cancellationToken);
    }

    public async Task<WorkspaceExportArtifactEntity?> TryClaimCleanupAsync(Guid id, int maximumAttempts, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumAttempts, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumAttempts, 10);
        await using var db = await CreateAsync(cancellationToken);
        var candidate = await db.WorkspaceExportArtifacts.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (candidate is null) return null;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Consistent job-before-artifact locking matches registration and publication.
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"WorkspaceExportJobs\" SET \"Id\" = \"Id\" WHERE \"Id\" = {candidate.JobId}", cancellationToken);
        var exhausted = await UpdateOneAsync(db,
            "UPDATE \"WorkspaceExportArtifacts\" SET \"Stage\" = 'attention', \"LockedBy\" = '', \"LockedUntil\" = NULL, "
            + "\"LastErrorCode\" = 'workspace_export_artifact_reconciliation_required', \"UpdatedAt\" = " + Now(db)
            + " WHERE \"Id\" = {0} AND " + CleanupPredicate(db) + " AND (\"CleanupAttemptCount\" >= {1} OR ("
            + "\"CreationAcknowledged\" = " + (db.Database.IsNpgsql() ? "FALSE" : "0") + " AND NOT (" + Future(db, "\"Deadline\"") + ")))",
            [id, maximumAttempts], cancellationToken);
        if (exhausted)
        {
            await transaction.CommitAsync(cancellationToken);
            return null;
        }
        var token = "v1:" + Guid.NewGuid().ToString("N");
        var leaseEnd = db.Database.IsNpgsql() ? "clock_timestamp() + interval '120 seconds'"
            : db.Database.IsSqlite() ? "strftime('%Y-%m-%d %H:%M:%f+00:00', 'now', '+120 seconds')"
            : "DATEADD(second, 120, SYSUTCDATETIME())";
        var changed = await UpdateOneAsync(db,
            "UPDATE \"WorkspaceExportArtifacts\" SET \"Stage\" = 'cleanup', \"CleanupAttemptCount\" = \"CleanupAttemptCount\" + 1, \"LockedBy\" = {0}, \"LockedUntil\" = " + leaseEnd
            + ", \"UpdatedAt\" = " + Now(db) + " WHERE \"Id\" = {1} AND " + CleanupPredicate(db), [token, id], cancellationToken);
        if (!changed) return null;
        var claimed = await db.WorkspaceExportArtifacts.AsNoTracking().SingleAsync(item => item.Id == id, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return claimed;
    }

    public async Task<bool> CompleteCleanupAsync(Guid id, string token, bool storageMissing, CancellationToken cancellationToken)
    {
        ValidateToken(token);
        await using var db = await CreateAsync(cancellationToken);
        var row = await CleanupOwned(db, id, token).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (row is null) return false;
        if (!row.CreationAcknowledged)
        {
            // Even a successful deletion cannot prove an unacknowledged create retry will not arrive later.
            return await DeferCleanupAsync(id, token,
                new WorkspaceExportFailure(row.CleanupAttemptCount + 1, false, 30,
                    "workspace_export_creation_uncertain", "Artifact creation requires reconciliation."), cancellationToken);
        }

        _ = storageMissing; // Both observed absence and fenced deletion are conclusive only after creation acknowledgement.
        return await UpdateOneAsync(db,
            "UPDATE \"WorkspaceExportArtifacts\" SET \"Stage\" = 'deleted', \"LockedBy\" = '', \"LockedUntil\" = NULL, "
            + "\"UpdatedAt\" = " + Now(db) + " WHERE " + CleanupOwnedPredicate(db), [id, token], cancellationToken);
    }

    public async Task<bool> DeferCleanupAsync(Guid id, string token, WorkspaceExportFailure failure, CancellationToken cancellationToken)
    {
        ValidateToken(token);
        if (failure.RetrySeconds is < 0 or > 1800 || string.IsNullOrWhiteSpace(failure.Code) || failure.Code.Length > 120)
            throw new ArgumentException("A bounded artifact cleanup failure is required.", nameof(failure));
        await using var db = await CreateAsync(cancellationToken);
        var retryTime = db.Database.IsNpgsql() ? "clock_timestamp() + {2} * interval '1 second'"
            : db.Database.IsSqlite() ? "strftime('%Y-%m-%d %H:%M:%f+00:00', 'now', '+' || {2} || ' seconds')"
            : "DATEADD(second, {2}, SYSUTCDATETIME())";
        var uncertainExpired = "\"CreationAcknowledged\" = " + (db.Database.IsNpgsql() ? "FALSE" : "0")
            + " AND NOT (" + Future(db, "\"Deadline\"") + ")";
        var stage = failure.IsTerminal ? "'attention'" : "CASE WHEN " + uncertainExpired + " THEN 'attention' ELSE 'cleanup' END";
        return await UpdateOneAsync(db, "UPDATE \"WorkspaceExportArtifacts\" SET \"Stage\" = " + stage
            + ", \"LockedBy\" = '', \"LockedUntil\" = NULL, \"NextAttemptAt\" = " + retryTime
            + ", \"LastErrorCode\" = {3}, \"UpdatedAt\" = " + Now(db)
            + " WHERE " + CleanupOwnedPredicate(db), [id, token, failure.RetrySeconds, failure.Code], cancellationToken);
    }

    private static IQueryable<WorkspaceExportArtifactEntity> CleanupEligible(KanbanDbContext db)
    {
        // Only fixed provider SQL fragments are composed; request values are separately parameterized.
        var sql = "SELECT * FROM \"WorkspaceExportArtifacts\" WHERE " + CleanupPredicate(db);
        return db.WorkspaceExportArtifacts.FromSqlRaw(sql);
    }

    private static string CleanupPredicate(KanbanDbContext db) =>
        "\"WorkflowVersion\" = 1 AND \"Stage\" IN ('create_pending', 'creation_started', 'created', 'uploaded', 'cleanup') AND NOT ("
        + Future(db, "\"NextAttemptAt\"") + ") AND (\"LockedUntil\" IS NULL OR NOT (" + Future(db, "\"LockedUntil\"")
        + ")) AND NOT EXISTS (SELECT 1 FROM \"WorkspaceExportJobs\" j WHERE j.\"Id\" = \"WorkspaceExportArtifacts\".\"JobId\""
        + " AND j.\"Status\" = 'processing' AND j.\"LockedBy\" = \"WorkspaceExportArtifacts\".\"AttemptToken\" AND "
        + Future(db, "j.\"LockedUntil\"") + " AND " + Future(db, "j.\"ExpiresAt\"") + ")";

    private static string CleanupOwnedPredicate(KanbanDbContext db) =>
        "\"Id\" = {0} AND \"WorkflowVersion\" = 1 AND \"Stage\" = 'cleanup' AND \"LockedBy\" = {1} AND "
        + Future(db, "\"LockedUntil\"");

    private static IQueryable<WorkspaceExportArtifactEntity> CleanupOwned(KanbanDbContext db, Guid id, string token)
    {
        var sql = "SELECT * FROM \"WorkspaceExportArtifacts\" WHERE " + CleanupOwnedPredicate(db);
        return db.WorkspaceExportArtifacts.FromSqlRaw(sql, id, token);
    }
}
