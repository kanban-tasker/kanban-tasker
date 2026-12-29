using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfWorkspaceExportArtifactRepository(IDbContextFactory<KanbanDbContext> factory)
    : IWorkspaceExportArtifactRepository
{
    public async Task<WorkspaceExportArtifactEntity?> RegisterAsync(Guid jobId, string attemptToken, CancellationToken cancellationToken)
    {
        ValidateToken(attemptToken);
        await using var db = await CreateAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await LockJobAsync(db, jobId, attemptToken, cancellationToken)) return null;
        var existing = await db.WorkspaceExportArtifacts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.JobId == jobId && item.AttemptToken == attemptToken, cancellationToken);
        if (existing is not null) return existing;
        var job = await db.WorkspaceExportJobs.AsNoTracking().SingleAsync(item => item.Id == jobId, cancellationToken);
        var now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        var id = Guid.NewGuid();
        var artifact = new WorkspaceExportArtifactEntity
        {
            Id = id, JobId = jobId, AttemptToken = attemptToken,
            BlobName = $"workspace-exports/{job.RequestedByUserProfileId}/{jobId:N}/{id:N}.zip",
            WriterLeaseId = Guid.NewGuid().ToString("D"), Deadline = job.ExpiresAt,
            NextAttemptAt = now, CreatedAt = now, UpdatedAt = now
        };
        db.WorkspaceExportArtifacts.Add(artifact);
        await db.SaveChangesAsync(cancellationToken);
        if (!await LockJobAsync(db, jobId, attemptToken, cancellationToken)) return null;
        await transaction.CommitAsync(cancellationToken);
        return artifact;
    }

    public Task<bool> BeginCreationAsync(Guid artifactId, string attemptToken, CancellationToken cancellationToken) =>
        AdvanceAsync(artifactId, attemptToken, "create_pending", "creation_started", cancellationToken);

    public Task<bool> AcknowledgeCreationAsync(Guid artifactId, string attemptToken, CancellationToken cancellationToken) =>
        AdvanceAsync(artifactId, attemptToken, "creation_started", "created", cancellationToken);

    public Task<bool> MarkUploadedAsync(Guid artifactId, string attemptToken, CancellationToken cancellationToken) =>
        AdvanceAsync(artifactId, attemptToken, "created", "uploaded", cancellationToken);

    private async Task<bool> AdvanceAsync(Guid id, string token, string expected, string next, CancellationToken cancellationToken)
    {
        ValidateToken(token);
        await using var db = await CreateAsync(cancellationToken);
        var artifact = await db.WorkspaceExportArtifacts.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (artifact is null || artifact.AttemptToken != token || artifact.WorkflowVersion != 1) return false;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await LockJobAsync(db, artifact.JobId, token, cancellationToken)) return false;
        var now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        var changed = await db.WorkspaceExportArtifacts.Where(item => item.Id == id && item.Stage == expected && item.WorkflowVersion == 1)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Stage, next)
                .SetProperty(item => item.CreationAcknowledged, next != "creation_started")
                .SetProperty(item => item.UpdatedAt, now), cancellationToken);
        if (changed != 1 || !await LockJobAsync(db, artifact.JobId, token, cancellationToken)) return false;
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> PublishAsync(Guid id, string token, WorkspaceExportArtifact result, CancellationToken cancellationToken)
    {
        ValidateToken(token);
        if (result.SizeBytes < 1 || result.RetentionHours is < 1 or > 168
            || result.Sha256.Length != 64 || result.Sha256.Any(character => !Uri.IsHexDigit(character)))
            throw new ArgumentException("A complete export artifact is required.", nameof(result));
        await using var db = await CreateAsync(cancellationToken);
        var artifact = await db.WorkspaceExportArtifacts.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (artifact is null || artifact.AttemptToken != token || artifact.WorkflowVersion != 1 || artifact.BlobName != result.BlobName) return false;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await LockJobAsync(db, artifact.JobId, token, cancellationToken)) return false;
        var now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        var changed = await db.WorkspaceExportArtifacts.Where(item => item.Id == id && item.Stage == "uploaded" && item.WorkflowVersion == 1)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Stage, "published")
                .SetProperty(item => item.Deadline, now.AddHours(result.RetentionHours))
                .SetProperty(item => item.UpdatedAt, now), cancellationToken);
        if (changed != 1 || !await LockJobAsync(db, artifact.JobId, token, cancellationToken)) return false;
        var published = await UpdateOneAsync(db,
            "UPDATE \"WorkspaceExportJobs\" SET \"Status\" = 'completed', \"BlobName\" = {2}, \"SizeBytes\" = {3}, "
            + "\"Sha256\" = {4}, \"CompletedAt\" = " + Now(db) + ", \"UpdatedAt\" = " + Now(db)
            + ", \"ExpiresAt\" = {5}, \"LockedBy\" = '', \"LockedUntil\" = NULL WHERE \"Id\" = {0} "
            + "AND \"Status\" = 'processing' AND \"LockedBy\" = {1} AND " + Future(db, "\"LockedUntil\"")
            + " AND " + Future(db, "\"ExpiresAt\""),
            [artifact.JobId, token, result.BlobName, result.SizeBytes, result.Sha256, now.AddHours(result.RetentionHours)], cancellationToken);
        if (!published) return false;
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private async Task<KanbanDbContext> CreateAsync(CancellationToken cancellationToken)
    {
        var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        return db;
    }

    private static Task<bool> LockJobAsync(KanbanDbContext db, Guid id, string token, CancellationToken cancellationToken) =>
        UpdateOneAsync(db, "UPDATE \"WorkspaceExportJobs\" SET \"UpdatedAt\" = " + Now(db)
            + " WHERE \"Id\" = {0} AND \"Status\" = 'processing' AND \"LockedBy\" = {1} AND "
            + Future(db, "\"LockedUntil\"") + " AND " + Future(db, "\"ExpiresAt\""), [id, token], cancellationToken);

    private static async Task<bool> UpdateOneAsync(KanbanDbContext db, string sql, object[] parameters, CancellationToken cancellationToken) =>
        await db.Database.ExecuteSqlRawAsync(sql, parameters, cancellationToken) == 1;

    private static string Now(KanbanDbContext db) => db.Database.IsNpgsql() ? "clock_timestamp()"
        : db.Database.IsSqlite() ? "strftime('%Y-%m-%d %H:%M:%f+00:00', 'now')" : "SYSUTCDATETIME()";

    private static string Future(KanbanDbContext db, string column) => db.Database.IsSqlite()
        ? $"julianday({column}) > julianday('now')" : $"{column} > {Now(db)}";

    private static void ValidateToken(string token)
    {
        if (token.Length != 35 || !token.StartsWith("v1:", StringComparison.Ordinal) || !Guid.TryParseExact(token[3..], "N", out _))
            throw new ArgumentException("A fresh export attempt token is required.", nameof(token));
    }
}
