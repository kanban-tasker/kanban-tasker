using System.Globalization;
using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Notifications;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Application.Admin;

public sealed partial class AdminObservabilityService(
    IAdminObservabilityRepository repository,
    IAdminReadRepository users,
    IBillingGateway billing,
    IOptions<AttachmentOptions> attachments,
    IOptions<NotificationOptions> notifications)
{
    public Task<AdminOverviewDto> OverviewAsync(CancellationToken ct) =>
        ReadAsync("overview.view", null, null, () => repository.OverviewAsync(ct), ct);

    public Task<AdminDeploymentActivityDto> DeploymentActivityAsync(CancellationToken ct) =>
        ReadAsync("operations.deployment_activity", null, null,
            () => repository.DeploymentActivityAsync(Grace("reminders"), Grace("exports"), Grace("attachment-cleanup"), ct), ct);

    public Task<AdminOperationsSummaryDto> OperationsSummaryAsync(CancellationToken ct) =>
        ReadAsync("operations.summary", null, null,
            () => repository.OperationsSummaryAsync(Grace("reminders"), Grace("exports"), Grace("attachment-cleanup"), ct), ct);

    public Task<AdminReadPageDto<AdminAuditDto>> AuditAsync(AdminReadFilter filter, CancellationToken ct) =>
        ReadAsync("audit.list", null, null, () =>
        {
            Validate(filter);
            return repository.AuditAsync(filter, ct);
        }, ct);

    public Task<AdminAuditDto> AuditDetailAsync(long id, CancellationToken ct) =>
        ReadAsync("audit.view", "audit", id.ToString(CultureInfo.InvariantCulture), async () =>
            await repository.AuditDetailAsync(id, ct) ?? throw new KeyNotFoundException("Audit event not found."), ct);

    public Task<IReadOnlyList<AdminIdentityDto>> IdentitiesAsync(int id, CancellationToken ct) =>
        UserReadAsync("users.identities", id, () => repository.IdentitiesAsync(id, ct), ct);

    public Task<AdminUsageDto> UsageAsync(int id, CancellationToken ct) =>
        UserReadAsync("users.usage", id, () => repository.UsageAsync(id, ct), ct);

    public Task<AdminLimitsDto> LimitsAsync(int id, CancellationToken ct) =>
        UserReadAsync("users.limits", id, async () =>
        {
            if (billing is NullBillingGateway { HasCommunityPolicy: true })
            {
                var local = await billing.GetEntitlementsAsync(id.ToString(CultureInfo.InvariantCulture), ct);
                return new AdminLimitsDto("disabled", local.GetBoolean("attachments.enabled"),
                    local.GetLong("attachments.storage_bytes"), null, null);
            }
            if (!billing.IsEnabled)
                return new AdminLimitsDto("disabled", true, AttachmentStorageLimits.EffectiveLimit(new(true, null, false), attachments.Value), null, null);
            try
            {
                var entitlements = await billing.GetEntitlementsAsync(id.ToString(CultureInfo.InvariantCulture), ct);
                var policy = new AttachmentStoragePolicy(entitlements.GetBoolean("attachments.enabled"), entitlements.GetLong("attachments.storage_bytes"), true);
                return new AdminLimitsDto("available", policy.AttachmentsEnabled,
                    AttachmentStorageLimits.EffectiveLimit(policy, attachments.Value), entitlements.GetNumber("max_boards"), entitlements.GetLong("max_tasks"));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { return new AdminLimitsDto("unavailable", null, null, null, null); }
        }, ct);

    public Task<AdminReadPageDto<AdminOperationDto>> OperationsAsync(string kind, AdminReadFilter filter, CancellationToken ct) =>
        ReadAsync("operations.list", null, null, () =>
        {
            ValidateOperation(kind, filter);
            return repository.OperationsAsync(kind, filter, Grace(kind), ct);
        }, ct);

    public Task<AdminOperationDto> OperationAsync(string kind, string id, CancellationToken ct) =>
        ReadAsync("operations.view", IsKind(kind) ? kind : null, IsValidId(kind, id) ? id : null, async () =>
        {
            ValidateOperation(kind, new AdminReadFilter { RecordId = id });
            return await repository.OperationAsync(kind, id, Grace(kind), ct) ?? throw new KeyNotFoundException("Operation not found.");
        }, ct);

    private Task<T> UserReadAsync<T>(string action, int id, Func<Task<T>> read, CancellationToken ct) =>
        ReadAsync(action, "user", id.ToString(CultureInfo.InvariantCulture), async () =>
        {
            if (!await users.UserExistsAsync(id, ct))
                throw new KeyNotFoundException("User not found.");
            return await read();
        }, ct);

    private async Task<T> ReadAsync<T>(string action, string? type, string? key, Func<Task<T>> read, CancellationToken ct)
    {
        T result;
        try { result = await read(); }
        catch (Exception exception)
        {
            var outcome = exception switch
            {
                ArgumentException => "invalid-request",
                KeyNotFoundException => "not-found",
                OperationCanceledException => "canceled",
                _ => "failed"
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await repository.RecordAsync(action, type, key, outcome, timeout.Token);
            throw;
        }
        await repository.RecordAsync(action, type, key,
            result is AdminLimitsDto { State: "unavailable" } ? "unavailable" : "succeeded", ct);
        return result;
    }

    private int Grace(string kind) => kind switch
    {
        "reminders" => Math.Max(60, Math.Clamp(notifications.Value.ReminderWorker.PollIntervalSeconds, 1, 3600) * 2),
        "attachment-cleanup" => Math.Max(60, Math.Clamp(attachments.Value.BlobDeletionCleanup.IntervalMinutes <= 0 ? 5 : attachments.Value.BlobDeletionCleanup.IntervalMinutes, 1, 1440) * 120),
        _ => 60
    };

    private static void Validate(AdminReadFilter filter)
    {
        if (filter.PageSize is < 1 or > 100 || filter.From > filter.To || filter.UserProfileId is <= 0)
            throw new ArgumentException("Invalid pagination, user, or date range.");
        string?[] values = [filter.Status, filter.Action, filter.ActorObjectId, filter.TargetType, filter.TargetKey, filter.RecordId, filter.Provider];
        if (values.Any(x => x is { Length: > 100 } || x?.Any(char.IsControl) == true))
            throw new ArgumentException("Invalid filter.");
        if (filter.CorrelationId is { Length: > 160 } || filter.CorrelationId?.Any(char.IsControl) == true)
            throw new ArgumentException("Invalid correlation ID.");
        if (filter.ActorObjectId is not null && !Guid.TryParse(filter.ActorObjectId, out _))
            throw new ArgumentException("Operator ID must be a GUID.");
    }

    private static void ValidateOperation(string kind, AdminReadFilter filter)
    {
        Validate(filter);
        if (filter.Action is not null || filter.ActorObjectId is not null || filter.TargetType is not null ||
            filter.TargetKey is not null || filter.CorrelationId is not null)
            throw new ArgumentException("Audit filters are not available for operations.");
        if (!IsKind(kind) || filter.RecordId is not null && !IsValidId(kind, filter.RecordId))
            throw new ArgumentException("Invalid operation kind or ID.");
        if (kind is "attachment-cleanup" or "export-artifacts" && filter.UserProfileId is not null || kind != "push-deliveries" && filter.Provider is not null)
            throw new ArgumentException("Filter is not available for this operation kind.");
        var statuses = kind switch
        {
            "email-outbox" => new[] { "queued", "sending", "sent", "failed" },
            "billing-inbox" => ["accepted", "processing", "failed", "processed", "exhausted"],
            "ai-accounting" => ["reservation_pending", "provider_in_progress", "response_persisted", "commit_pending", "release_pending", "completed", "released", "reconciliation_required"],
            "export-artifacts" => ["create_pending", "creation_started", "created", "uploaded", "published", "cleanup", "deleted", "attention"],
            "reminders" => new[] { "scheduled", "processing", "delivered", "suspended_workspace", "canceled", "failed", "expired", "skipped", "unconfirmed" },
            "push-deliveries" => ["delivered", "skipped", "permanent_failure", "transient_failure", "rejected", "expired"],
            _ => ["queued", "processing", "completed", "failed", "canceled", "expired"]
        };
        if (filter.Status is not null && !statuses.Contains(filter.Status) ||
            filter.Provider is not null && filter.Provider is not ("web_push" or "apns" or "wns" or "fcm"))
            throw new ArgumentException("Invalid status or provider.");
    }

    private static bool IsKind(string kind) => kind is "reminders" or "push-deliveries" or "exports" or "attachment-cleanup"
        or "email-outbox" or "billing-inbox" or "ai-accounting" or "export-artifacts";
    private static bool IsValidId(string kind, string id) => kind is "exports" or "export-artifacts"
        ? Guid.TryParse(id, out var guid) && guid != Guid.Empty
        : long.TryParse(id, out var number) && number > 0;
}
