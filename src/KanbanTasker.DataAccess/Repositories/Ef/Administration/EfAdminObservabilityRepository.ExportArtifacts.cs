using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfAdminObservabilityRepository
{
    private async Task<AdminReadPageDto<AdminOperationDto>> ExportArtifactOperationsAsync(
        AdminReadFilter filter, int graceSeconds, CancellationToken cancellationToken)
    {
        const string kind = "export-artifacts";
        AdminReadSql.ValidateCursor(filter.Cursor, kind, true);
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var query = new AdminReadSql(db, "WorkspaceExportArtifacts", "CreatedAt");
        var current = query.DateParameter(now);
        var activeOwner = ActiveExportOwner(db, current);
        query.Dates(filter);
        query.Equal("Stage", filter.Status);
        if (filter.RecordId is not null)
            query.Equal("Id", Guid.Parse(filter.RecordId));
        if (filter.AttentionOnly)
        {
            var overdue = query.DateParameter(now.AddSeconds(-graceSeconds));
            query.Where($"\"Stage\" = 'attention' OR (NOT ({activeOwner}) AND \"Stage\" NOT IN ('published','deleted') AND ("
                + $"{query.Time("Deadline")} <= {current} OR "
                + $"(\"LockedUntil\" IS NOT NULL AND {query.Time("LockedUntil")} < {current}) OR "
                + $"(\"LockedUntil\" IS NULL AND {query.Time("NextAttemptAt")} < {overdue})))");
        }

        // Independent tombstones intentionally have no user foreign key. Never load blob names or lease tokens here.
        var count = await query.CountAsync(cancellationToken);
        var rows = await query.ProjectPageAsync<ExportArtifactRecoveryRow>(filter, kind,
            "\"Id\", \"Stage\", \"CleanupAttemptCount\", \"CreatedAt\", \"UpdatedAt\", \"Deadline\", \"NextAttemptAt\", \"LockedUntil\", "
                + $"CASE WHEN {activeOwner} THEN 1 ELSE 0 END AS \"ActiveOwner\"",
            cancellationToken, guidId: true);
        var items = rows.Take(filter.PageSize).Select(row => row.Operation(now, graceSeconds)).ToArray();
        var last = items.LastOrDefault();
        return new(items, rows.Count > filter.PageSize && last is not null
            ? AdminReadSql.Cursor(kind, last.CreatedAt, last.Id) : null, count);
    }

    private static string ActiveExportOwner(KanbanDbContext db, string current)
    {
        var lease = db.Database.IsSqlite() ? AdminReadSql.SqliteTime("j.\"LockedUntil\"") : "j.\"LockedUntil\"";
        var deadline = db.Database.IsSqlite() ? AdminReadSql.SqliteTime("j.\"ExpiresAt\"") : "j.\"ExpiresAt\"";
        return "EXISTS (SELECT 1 FROM \"WorkspaceExportJobs\" j WHERE j.\"Id\" = \"WorkspaceExportArtifacts\".\"JobId\" "
            + "AND j.\"LockedBy\" = \"WorkspaceExportArtifacts\".\"AttemptToken\" AND j.\"Status\" = 'processing' "
            + $"AND {lease} > {current} AND {deadline} > {current})";
    }

    private sealed class ExportArtifactRecoveryRow
    {
        public Guid Id { get; set; }
        public string Stage { get; set; } = string.Empty;
        public int CleanupAttemptCount { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public DateTimeOffset Deadline { get; set; }
        public DateTimeOffset NextAttemptAt { get; set; }
        public DateTimeOffset? LockedUntil { get; set; }
        public int ActiveOwner { get; set; }

        public AdminOperationDto Operation(DateTimeOffset now, int grace) => new(
            Id.ToString("D"), "export-artifacts", Stage, null, null, null, null, null, null,
            CleanupAttemptCount, CreatedAt, UpdatedAt, null, NextAttemptAt, LockedUntil, null, null, Deadline,
            Stage == "attention" ? "reconciliation_required" : null, null, Attention(now, grace), now);

        private string? Attention(DateTimeOffset now, int grace)
        {
            if (Stage is "published" or "deleted") return null;
            if (Stage == "attention") return "reconciliation_required";
            if (ActiveOwner == 1) return null;
            if (Deadline <= now) return "deadline_expired";
            if (LockedUntil < now) return "lease_expired";
            return LockedUntil is null && NextAttemptAt < now.AddSeconds(-grace) ? "overdue" : null;
        }
    }
}
