using System.Globalization;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfAdminObservabilityRepository
{
    private async Task<AdminReadPageDto<AdminOperationDto>> RecoveryOperationsAsync(
        string kind, AdminReadFilter filter, int graceSeconds, CancellationToken cancellationToken)
    {
        AdminReadSql.ValidateCursor(filter.Cursor, kind, false);
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var table = kind switch
        {
            "email-outbox" => "TransactionalEmailOutboxMessages",
            "billing-inbox" => "BillingProductEventInbox",
            "ai-accounting" => "AiAccountingOperations",
            _ => throw new ArgumentException("Invalid recovery kind.")
        };
        var query = new AdminReadSql(db, table, "CreatedAt");
        query.Dates(filter);
        query.Equal("Status", filter.Status);
        if (filter.RecordId is not null)
            query.Equal("Id", long.Parse(filter.RecordId, CultureInfo.InvariantCulture));
        if (filter.UserProfileId is { } userId)
            query.Equal(kind == "billing-inbox" ? "AccountId" : "UserProfileId",
                kind == "billing-inbox" ? userId.ToString(CultureInfo.InvariantCulture) : userId);
        if (filter.AttentionOnly)
            ApplyRecoveryAttention(query, kind, now, graceSeconds);

        var count = await query.CountAsync(cancellationToken);
        var rows = kind == "email-outbox"
            ? (await query.ProjectPageAsync<EmailRecoveryRow>(filter, kind, EmailProjection, cancellationToken))
                .Select(row => row.Operation(now, graceSeconds)).ToList()
            : (await query.ProjectPageAsync<AccountingRecoveryRow>(filter, kind,
                AccountingProjection(kind), cancellationToken)).Select(row => row.Operation(kind, now, graceSeconds)).ToList();
        var items = rows.Take(filter.PageSize).ToArray();
        var last = items.LastOrDefault();
        return new(items, rows.Count > filter.PageSize && last is not null
            ? AdminReadSql.Cursor(kind, last.CreatedAt, last.Id) : null, count);
    }

    private static void ApplyRecoveryAttention(AdminReadSql query, string kind, DateTimeOffset now, int graceSeconds)
    {
        var offset = kind != "email-outbox";
        var overdue = query.DateParameter(now.AddSeconds(-graceSeconds), offset);
        var current = query.DateParameter(now, offset);
        var terminal = kind switch
        {
            "email-outbox" => "'failed'",
            "billing-inbox" => "'exhausted'",
            _ => "'reconciliation_required'"
        };
        var active = kind switch
        {
            "email-outbox" => "'queued','sending'",
            "billing-inbox" => "'accepted','processing','failed'",
            _ => "'reservation_pending','provider_in_progress','response_persisted','commit_pending','release_pending'"
        };
        query.Where($"\"Status\" IN ({terminal}) OR (\"Status\" IN ({active}) AND "
            + $"((\"LockedUntil\" IS NOT NULL AND {query.Time("LockedUntil", offset)} < {current}) OR "
            + $"(\"LockedUntil\" IS NULL AND {query.Time("NextAttemptAt", offset)} < {overdue})))");
    }

    private const string EmailProjection = "\"Id\", \"Status\", \"UserProfileId\", \"AttemptCount\", \"CreatedAt\", \"UpdatedAt\", \"NextAttemptAt\", \"LockedUntil\", \"SentAt\", \"FailedAt\"";

    private static string AccountingProjection(string kind) => kind == "billing-inbox"
        ? "\"Id\", \"Status\", \"AttemptCount\", \"CreatedAt\", \"NextAttemptAt\", \"LockedUntil\", \"ProcessedAt\" AS \"CompletedAt\""
        : "\"Id\", \"Status\", \"RecoveryAttempts\" AS \"AttemptCount\", \"CreatedAt\", \"NextAttemptAt\", \"LockedUntil\", \"CompletedAt\"";

    private static string? RecoveryAttention(string status, DateTimeOffset next, DateTimeOffset? lease,
        DateTimeOffset now, int graceSeconds)
    {
        if (status is "failed" or "exhausted" or "reconciliation_required")
            return status == "failed" ? "failed" : "reconciliation_required";
        if (status is "sent" or "processed" or "completed" or "released") return null;
        if (lease < now) return "lease_expired";
        return lease is null && next < now.AddSeconds(-graceSeconds) ? "overdue" : null;
    }

    private sealed class EmailRecoveryRow
    {
        public long Id { get; set; }
        public string Status { get; set; } = string.Empty;
        public int? UserProfileId { get; set; }
        public int AttemptCount { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public DateTime NextAttemptAt { get; set; }
        public DateTime? LockedUntil { get; set; }
        public DateTimeOffset? SentAt { get; set; }
        public DateTimeOffset? FailedAt { get; set; }

        public AdminOperationDto Operation(DateTimeOffset now, int grace) => new(
            Id.ToString(CultureInfo.InvariantCulture), "email-outbox", Status, UserProfileId, null, null, null, null, null,
            AttemptCount, CreatedAt, UpdatedAt, null, Utc(NextAttemptAt), Utc(LockedUntil), SentAt, null, null,
            Status == "failed" ? "operation_failed" : null, null,
            RecoveryAttention(Status, Utc(NextAttemptAt)!.Value, Utc(LockedUntil), now, grace), now);
    }

    private sealed class AccountingRecoveryRow
    {
        public long Id { get; set; }
        public string Status { get; set; } = string.Empty;
        public int AttemptCount { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset NextAttemptAt { get; set; }
        public DateTimeOffset? LockedUntil { get; set; }
        public DateTimeOffset? CompletedAt { get; set; }

        public AdminOperationDto Operation(string kind, DateTimeOffset now, int grace) => new(
            Id.ToString(CultureInfo.InvariantCulture), kind, Status, null, null, null, null, null, null,
            AttemptCount, CreatedAt, null, null, NextAttemptAt, LockedUntil, CompletedAt, null, null,
            Status is "exhausted" or "reconciliation_required" ? "reconciliation_required" : null, null,
            RecoveryAttention(Status, NextAttemptAt, LockedUntil, now, grace), now);
    }
}
