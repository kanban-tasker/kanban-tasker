using System.Globalization;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfAdminObservabilityRepository(
    IDbContextFactory<KanbanDbContext> factory,
    IAdminAuditContext audit,
    TimeProvider clock) : IAdminObservabilityRepository
{
    public async Task RecordAsync(string action, string? targetType, string? targetKey, string outcome, CancellationToken ct)
    {
        var actor = audit.Current ?? throw new InvalidOperationException("Admin audit identity is required.");
        await using var db = await factory.CreateDbContextAsync(ct);
        db.AdminAuditEvents.Add(new AdminAuditEventEntity
        {
            TenantId = actor.TenantId,
            ActorObjectId = actor.ObjectId,
            Action = action,
            TargetType = targetType,
            TargetKey = targetKey,
            Outcome = outcome,
            OccurredAt = clock.GetUtcNow(),
            CorrelationId = actor.CorrelationId
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<AdminIdentityDto>> IdentitiesAsync(int id, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.UserIdentities.AsNoTracking().Where(x => x.UserProfileId == id)
            .OrderBy(x => x.Id)
            .Select(x => new AdminIdentityDto(x.Provider, x.Email, x.EmailVerified, x.CreatedAt, x.LastUsedAt))
            .ToListAsync(ct);
    }

    public async Task<AdminUsageDto> UsageAsync(int id, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var storage = await AttachmentUsageQueries.ReadAsync(db, id, ct);
        return new(storage.UsedBytes, storage.ReservedBytes,
            await PlanUsageQueries.ActiveBoards(db, id).CountAsync(ct),
            await PlanUsageQueries.ActiveTasks(db, id).CountAsync(ct));
    }

    public async Task<AdminOverviewDto> OverviewAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow();
        var users = await AdminUserActivityQuery.CountAsync(db, now, ct);
        var created7 = await CountUsersAsync(db, "CreatedAt", now.AddDays(-7), now, ct);
        var created30 = await CountUsersAsync(db, "CreatedAt", now.AddDays(-30), now, ct);
        var feedback = await db.UserFeedback.CountAsync(x => x.Status == "new", ct);
        var announcements = new AdminReadSql(db, "AppAnnouncements", "StartsAt");
        var current = announcements.DateParameter(now);
        announcements.Where($"\"ArchivedAt\" IS NULL AND {announcements.Time("StartsAt")} <= {current} AND (\"EndsAt\" IS NULL OR {announcements.Time("EndsAt")} > {current})");
        var active = await announcements.CountAsync(ct);
        var scheduled = new AdminReadSql(db, "AppAnnouncements", "StartsAt");
        scheduled.Where($"\"ArchivedAt\" IS NULL AND {scheduled.Time("StartsAt")} > {scheduled.DateParameter(now)}");
        return new(users.TotalUsers, users.Active7Days, users.Active30Days, created7, created30, feedback, active, await scheduled.CountAsync(ct), now, users.EstablishedActive30Days, users.EstablishedActive7Days);
    }

    private static Task<int> CountUsersAsync(KanbanDbContext db, string column, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var query = new AdminReadSql(db, "UserProfiles", column);
        query.Dates(new AdminReadFilter { From = from, To = to });
        return query.CountAsync(ct);
    }

    public async Task<AdminReadPageDto<AdminAuditDto>> AuditAsync(AdminReadFilter filter, CancellationToken ct)
    {
        AdminReadSql.ValidateCursor(filter.Cursor, "audit", false);
        await using var db = await factory.CreateDbContextAsync(ct);
        var query = new AdminReadSql(db, "AdminAuditEvents", "OccurredAt");
        query.Dates(filter);
        query.Equal("Action", filter.Action);
        query.Equal("Outcome", filter.Status);
        query.Equal("ActorObjectId", filter.ActorObjectId);
        query.Equal("CorrelationId", filter.CorrelationId);
        ApplyAuditTarget(query, filter);
        var count = await query.CountAsync(ct);
        var rows = await query.PageAsync<AdminAuditEventEntity>(filter, "audit", false, ct);
        var items = rows.Take(filter.PageSize).Select(MapAudit).ToList();
        var last = items.LastOrDefault();
        return new(items, rows.Count > filter.PageSize && last is not null
            ? AdminReadSql.Cursor("audit", last.OccurredAt, last.Id.ToString(CultureInfo.InvariantCulture)) : null, count);
    }

    public async Task<AdminAuditDto?> AuditDetailAsync(long id, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.AdminAuditEvents.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        return row is null ? null : MapAudit(row);
    }

    private static void ApplyAuditTarget(AdminReadSql query, AdminReadFilter filter)
    {
        if (filter.TargetType is not null)
            query.Where($"COALESCE(\"TargetType\", {LegacyTargetType}) = {query.Parameter(filter.TargetType)}");
        if (filter.TargetKey is not null)
        {
            var key = query.Parameter(filter.TargetKey);
            var legacy = long.TryParse(filter.TargetKey, out var id)
                ? $" OR (\"TargetKey\" IS NULL AND COALESCE(\"AnnouncementId\", \"TargetId\") = {query.Parameter(id)})" : "";
            query.Where($"(\"TargetKey\" = {key}{legacy})");
        }
    }

    private const string LegacyTargetType = "CASE WHEN \"AnnouncementId\" IS NOT NULL THEN 'announcement' WHEN \"Action\" IN ('users.view','users.workspaces','users.billing','feedback.list') THEN 'user' WHEN \"Action\" IN ('announcements.view','announcements.update','announcements.archive','announcements.create') THEN 'announcement' WHEN \"Action\" IN ('feedback.view','feedback.status') THEN 'feedback' WHEN \"Action\" = 'feedback.screenshot' THEN 'feedback-attachment' ELSE NULL END";

    private static AdminAuditDto MapAudit(AdminAuditEventEntity row)
    {
        var type = row.TargetType ?? (row.AnnouncementId is not null ? "announcement" : row.Action switch
        {
            "users.view" or "users.workspaces" or "users.billing" or "feedback.list" => "user",
            "announcements.view" or "announcements.update" or "announcements.archive" or "announcements.create" => "announcement",
            "feedback.view" or "feedback.status" => "feedback",
            "feedback.screenshot" => "feedback-attachment",
            _ => null
        });
        var key = row.TargetKey ?? (row.AnnouncementId ?? row.TargetId)?.ToString(CultureInfo.InvariantCulture);
        return new(row.Id, row.TenantId, row.ActorObjectId, row.Action, row.Outcome, key is null ? null : type, key, row.OccurredAt, row.CorrelationId);
    }
}
