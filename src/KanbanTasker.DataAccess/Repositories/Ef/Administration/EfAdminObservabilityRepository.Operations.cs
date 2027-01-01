using System.Globalization;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfAdminObservabilityRepository
{
    public async Task<AdminReadPageDto<AdminOperationDto>> OperationsAsync(
        string kind, AdminReadFilter filter, int graceSeconds, CancellationToken ct)
    {
        if (kind == "export-artifacts")
            return await ExportArtifactOperationsAsync(filter, graceSeconds, ct);

        if (kind is "email-outbox" or "billing-inbox" or "ai-accounting")
            return await RecoveryOperationsAsync(kind, filter, graceSeconds, ct);

        AdminReadSql.ValidateCursor(filter.Cursor, kind, kind == "exports");
        await using var db = await factory.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow();
        var table = kind switch
        {
            "reminders" => "TaskReminderJobs",
            "push-deliveries" => "NotificationDeliveryAttempts",
            "exports" => "WorkspaceExportJobs",
            "attachment-cleanup" => "AttachmentBlobDeletionJobs",
            _ => throw new ArgumentException("Invalid operation kind.")
        };
        var query = new AdminReadSql(db, table, "CreatedAt", kind is "exports" or "attachment-cleanup");
        query.Dates(filter);
        if (kind == "reminders" && filter.Status is "delivered" or "expired" or "failed" or "skipped" or "unconfirmed")
            query.Where($"{ReminderResult} = {query.Parameter(filter.Status)}");
        else
            query.Equal(kind == "push-deliveries" ? "Outcome" : "Status", filter.Status);
        if (filter.RecordId is not null)
            query.Equal("Id", kind == "exports" ? Guid.Parse(filter.RecordId) : long.Parse(filter.RecordId, CultureInfo.InvariantCulture));
        ApplyUserFilter(query, kind, filter.UserProfileId);
        if (filter.Provider is not null)
            query.Equal("Provider", filter.Provider);
        if (filter.AttentionOnly)
            ApplyAttention(query, kind, now, graceSeconds);
        var count = await query.CountAsync(ct);
        var rows = kind switch
        {
            "reminders" => await ReminderRowsAsync(db, query, filter, now, graceSeconds, ct),
            "exports" => (await query.PageAsync<WorkspaceExportJobEntity>(filter, kind, true, ct)).Select(x => MapExport(x, now, graceSeconds)).ToList(),
            "attachment-cleanup" => (await query.PageAsync<AttachmentBlobDeletionJobEntity>(filter, kind, false, ct)).Select(x => MapCleanup(x, now, graceSeconds)).ToList(),
            _ => await PushRowsAsync(db, query, filter, now, ct)
        };
        var items = rows.Take(filter.PageSize).ToList();
        var last = items.LastOrDefault();
        return new(items, rows.Count > filter.PageSize && last is not null
            ? AdminReadSql.Cursor(kind, last.CreatedAt, last.Id) : null, count);
    }

    public async Task<AdminOperationDto?> OperationAsync(string kind, string id, int graceSeconds, CancellationToken ct)
    {
        var page = await OperationsAsync(kind, new AdminReadFilter { RecordId = id, AttentionOnly = false, PageSize = 1 }, graceSeconds, ct);
        return page.Items.SingleOrDefault();
    }

    private static void ApplyUserFilter(AdminReadSql query, string kind, int? userId)
    {
        if (userId is null)
            return;
        if (kind == "push-deliveries")
        {
            var id = query.Parameter(userId.Value);
            // A shared installation may have switched accounts since this attempt.
            // Match the same owner as PushRowsAsync, preferring the original job.
            query.Where($"""
                ("TaskReminderJobId" IN (SELECT "Id" FROM "TaskReminderJobs" WHERE "UserProfileId" = {id})
                OR ("TaskReminderJobId" IS NULL AND "PushEndpointId" IN (
                    SELECT "Id" FROM "NotificationPushEndpoints" WHERE "UserProfileId" = {id})))
                """);
        }
        else
            query.Equal(kind == "exports" ? "RequestedByUserProfileId" : "UserProfileId", userId);
    }

    private static void ApplyAttention(AdminReadSql query, string kind, DateTimeOffset now, int graceSeconds)
    {
        if (kind == "push-deliveries")
        {
            query.Where("\"Outcome\" IN ('transient_failure', 'permanent_failure', 'rejected', 'expired')");
            return;
        }
        var offset = kind == "exports";
        var overdue = query.DateParameter(now.AddSeconds(-graceSeconds), offset);
        var current = query.DateParameter(now, offset);
        var queued = OverduePredicate(query, kind, overdue);
        var failed = kind == "reminders" ? $"{ReminderResult} = 'failed'" : "\"Status\" = 'failed'";
        query.Where($"{failed} OR ({queued}{ActiveWorkspace(kind)}) OR (\"Status\" = 'processing' AND {query.Time("LockedUntil", offset)} < {current}{ActiveWorkspace(kind)})");
    }

    private static string ActiveWorkspace(string kind) => kind == "reminders"
        ? " AND \"WorkspaceId\" IN (SELECT \"Id\" FROM \"Workspaces\" WHERE \"ArchivedAt\" IS NULL AND \"DeletionStartedAt\" IS NULL)"
        : "";

    private static string OverduePredicate(AdminReadSql query, string kind, string threshold)
    {
        var scheduled = kind == "reminders" ? "scheduled" : "queued";
        var notify = kind == "reminders" ? $" AND {query.Time("NotifyAt", false)} < {threshold}" : "";
        return $"\"Status\" = '{scheduled}' AND {query.Time("NextAttemptAt", kind == "exports")} < {threshold}{notify}";
    }

    // Earlier workers used 'delivered' for every completed dispatch. Apply the same
    // evidence order as ReminderDeliveryHistory before counting and paging those jobs.
    private const string ReminderResult = """
        CASE WHEN "Status" = 'expired' AND EXISTS (
            SELECT 1 FROM "NotificationDeliveryAttempts" accepted
            WHERE accepted."TaskReminderJobId" = "TaskReminderJobs"."Id" AND accepted."Outcome" = 'delivered')
            THEN 'delivered'
        WHEN "Status" <> 'delivered' THEN "Status"
        ELSE (SELECT CASE MAX(CASE
            WHEN a."Outcome" = 'delivered' THEN 3
            WHEN a."Outcome" IN ('permanent_failure', 'transient_failure', 'rejected') THEN 2
            WHEN a."Outcome" = 'skipped' THEN 1 ELSE 0 END)
            WHEN 3 THEN 'delivered' WHEN 2 THEN 'failed' WHEN 1 THEN 'skipped' ELSE 'unconfirmed' END
            FROM "NotificationDeliveryAttempts" a WHERE a."TaskReminderJobId" = "TaskReminderJobs"."Id")
        END
        """;

    private static async Task<List<AdminOperationDto>> ReminderRowsAsync(
        KanbanDbContext db, AdminReadSql query, AdminReadFilter filter, DateTimeOffset now, int grace, CancellationToken ct)
    {
        var rows = await query.PageAsync<TaskReminderJobEntity>(filter, "reminders", false, ct);
        var completed = rows.Where(job => job.Status is "delivered" or "expired").Select(job => job.Id).ToArray();
        Dictionary<long, ReminderDeliveryHistory> history = completed.Length == 0
            ? []
            : await ReminderDeliveryHistory.ForJobs(db, completed).ToDictionaryAsync(x => x.JobId, ct);
        var workspaceIds = rows.Select(x => x.WorkspaceId).Distinct().ToArray();
        var active = await db.Workspaces.AsNoTracking()
            .Where(x => workspaceIds.Contains(x.Id) && x.ArchivedAt == null && x.DeletionStartedAt == null)
            .Select(x => x.Id).ToListAsync(ct);
        return rows.Select(x =>
        {
            var item = MapReminder(x, history.GetValueOrDefault(x.Id), now, grace);
            return item.Status != "failed" && !active.Contains(x.WorkspaceId)
                ? item with { AttentionReason = null }
                : item;
        }).ToList();
    }

    private static async Task<List<AdminOperationDto>> PushRowsAsync(
        KanbanDbContext db, AdminReadSql query, AdminReadFilter filter, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await query.PageAsync<NotificationDeliveryAttemptEntity>(filter, "push-deliveries", false, ct);
        var ids = rows.Select(x => x.Id).ToArray();
        var users = await db.NotificationDeliveryAttempts.AsNoTracking().Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, UserId = x.TaskReminderJob != null ? (int?)x.TaskReminderJob.UserProfileId : x.PushEndpoint != null ? x.PushEndpoint.UserProfileId : (int?)null })
            .ToDictionaryAsync(x => x.Id, x => x.UserId, ct);
        return rows.Select(x => new AdminOperationDto(
            x.Id.ToString(CultureInfo.InvariantCulture), "push-deliveries", x.Outcome, users.GetValueOrDefault(x.Id),
            null, null, null, x.TaskReminderJobId, SafeProvider(x.Provider), null, Utc(x.CreatedAt)!.Value,
            null, null, null, null, null, null, null, SafePushError(x.ErrorCode), null,
            x.Outcome is "transient_failure" or "permanent_failure" or "rejected" or "expired" ? "historical_failure" : null, now)).ToList();
    }

    private static AdminOperationDto MapReminder(TaskReminderJobEntity x, ReminderDeliveryHistory? history,
        DateTimeOffset now, int grace)
    {
        var (status, code) = (x.Status, history) switch
        {
            ("delivered" or "expired", { Outcome: "delivered" }) => ("delivered", ""),
            ("delivered", { Outcome: "permanent_failure" or "transient_failure" or "rejected" } failure) => ("failed", failure.ErrorCode),
            ("delivered", { Outcome: "skipped" } skipped) => ("skipped", skipped.ErrorCode),
            ("delivered", _) => ("unconfirmed", "delivery_unconfirmed"),
            _ => (x.Status, x.LastErrorCode)
        };
        var next = status is "scheduled" or "processing" ? Utc(x.NextAttemptAt) : null;
        return new(x.Id.ToString(CultureInfo.InvariantCulture), "reminders", status, x.UserProfileId, x.WorkspaceId, x.TaskId,
            null, null, null, x.AttemptCount, Utc(x.CreatedAt)!.Value, Utc(x.UpdatedAt), Utc(x.NotifyAt), next,
            Utc(x.LockedUntil), status == "delivered" ? Utc(x.DeliveredAt ?? history?.CreatedAt) : null,
            status == "delivered" ? null : Utc(x.CanceledAt), null, SafePushError(code), null,
            Attention(status, next, Utc(x.LockedUntil), now, grace, Utc(x.NotifyAt)), now);
    }

    private static AdminOperationDto MapExport(WorkspaceExportJobEntity x, DateTimeOffset now, int grace) => new(
        x.Id.ToString(), "exports", x.Status, x.RequestedByUserProfileId, x.WorkspaceId, null, null, null, null,
        x.AttemptCount, x.CreatedAt, x.UpdatedAt, null, x.NextAttemptAt, x.LockedUntil, x.CompletedAt, null,
        x.ExpiresAt, SafeError(x.LastErrorCode), null, Attention(x.Status, x.NextAttemptAt, x.LockedUntil, now, grace), now);

    private static AdminOperationDto MapCleanup(AttachmentBlobDeletionJobEntity x, DateTimeOffset now, int grace) => new(
        x.Id.ToString(CultureInfo.InvariantCulture), "attachment-cleanup", x.Status, null, null, null, x.AttachmentId,
        null, null, x.AttemptCount, x.CreatedAt, x.UpdatedAt, null, Utc(x.NextAttemptAt), Utc(x.LockedUntil),
        x.CompletedAt, null, null, SafeError(x.LastErrorCode), SafeReason(x.Reason),
        Attention(x.Status, Utc(x.NextAttemptAt), Utc(x.LockedUntil), now, grace), now);

    private static string? Attention(string status, DateTimeOffset? next, DateTimeOffset? lease, DateTimeOffset now, int grace, DateTimeOffset? scheduled = null) => status switch
    {
        "failed" => "failed",
        "processing" when lease < now => "lease_expired",
        "queued" or "scheduled" when next < now.AddSeconds(-grace) && (scheduled is null || scheduled < now.AddSeconds(-grace)) => "overdue",
        _ => null
    };

    private static DateTimeOffset? Utc(DateTime? value) => value is null ? null : new DateTimeOffset(DateTime.SpecifyKind(value.Value, DateTimeKind.Utc));

    private static string SafeProvider(string value) => value is "web_push" or "apns" or "wns" or "fcm" ? value : "unknown";

    private static string? SafeReason(string value) => value switch
    {
        "attachment_deleted" or "upload_expired" or "workspace_deleted" or "account_deleted" => value,
        "" => null,
        _ => "cleanup_requested"
    };

    // Providers can return arbitrary strings. Do not expose raw provider messages,
    // unrecognized reason codes or prefix matches that could embed private values.
    private static string? SafePushError(string value) => value switch
    {
        "no_active_endpoints" or "preferences_disabled" or "provider_exception" or "reminder_ineligible" or
        "delivery_unconfirmed" or "delivery_failed" or "transient_delivery_failure" or
        "subscription_gone" or "subscription_rejected" or "invalid_subscription" or "web_push_failed" or
        "web_push_disabled" or "web_push_not_configured" or
        "web_push_auth" or "web_push_408" or "web_push_429" or "web_push_invalid_request" or
        "fcm_invalid_request" or "apns_invalid_request" or "wns_413" or "wns_408" or "apns_408" or "fcm_408" or
        "Forbidden" or "ExpiredProviderToken" or
        "fcm_unregistered" or "fcm_sender_id_mismatch" or "fcm_invalid_argument" or "fcm_disabled" or
        "fcm_project_missing" or "fcm_project_invalid" or "fcm_environment_missing" or "fcm_environment_invalid" or
        "fcm_private_smoke_expired" or "fcm_unavailable" or "fcm_internal" or "fcm_quota_exceeded" or
        "fcm_third_party_auth_error" or "fcm_unspecified_error" or
        "apns_disabled" or "apns_not_configured" or "BadDeviceToken" or "DeviceTokenNotForTopic" or
        "Unregistered" or "TooManyRequests" or "ServiceUnavailable" or "InternalServerError" or
        "wns_disabled" or "wns_not_configured" or
        "fcm_400" or "fcm_401" or "fcm_403" or "fcm_404" or "fcm_410" or "fcm_429" or "fcm_500" or "fcm_503" or
        "apns_400" or "apns_401" or "apns_403" or "apns_404" or "apns_410" or "apns_429" or "apns_500" or "apns_503" or
        "wns_400" or "wns_401" or "wns_403" or "wns_404" or "wns_410" or "wns_429" or "wns_500" or "wns_503" => value,
        _ => SafeError(value)
    };

    private static string? SafeError(string value) => value switch
    {
        "" => null,
        "blob_delete_failed" or "workspace_archived" or "workspace_archived_during_processing" or
        "workspace_restore_expired" or "workspace_restore_ineligible" or "reminder_delivery_expired" or
        "export_failed" or "workspace_export_failed" or "workspace_export_integrity_failed" or
        "workspace_not_found" or "endpoint_gone" or "provider_unavailable" => value,
        _ => "operation_failed"
    };
}
