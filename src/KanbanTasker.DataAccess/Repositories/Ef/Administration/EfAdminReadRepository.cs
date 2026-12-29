using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfAdminReadRepository(
    IDbContextFactory<KanbanDbContext> factory,
    IAdminAuditContext audit,
    TimeProvider clock) : IAdminReadRepository
{
    public async Task<AdminUsersPageDto> UsersAsync(string? search, int? activeWithinDays, long? cursor, int pageSize, CancellationToken ct, int? createdWithinDays = null, int? createdMoreThanDays = null,
        string? signupPlatform = null, string? lastSignInPlatform = null, string? lastActivePlatform = null)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow();
        var query = AdminUserActivityQuery.Users(db, now, activeWithinDays, createdWithinDays, createdMoreThanDays);
        if (signupPlatform is not null)
            query = query.Where(x => (x.SignupPlatform ?? AccountPlatforms.Unknown) == signupPlatform);
        if (lastSignInPlatform is not null)
            query = query.Where(x => (x.LastSignInPlatform ?? AccountPlatforms.Unknown) == lastSignInPlatform);
        if (lastActivePlatform is not null)
            query = query.Where(x => (x.LastActivePlatform ?? AccountPlatforms.Unknown) == lastActivePlatform);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var normalized = search.Trim().ToUpperInvariant();
            if (int.TryParse(normalized, out var id))
                query = query.Where(x => x.Id == id);
            else
                query = query.Where(x => x.Email.ToUpper().Contains(normalized) || x.Identities.Any(i => i.Email.ToUpper().Contains(normalized)));
        }
        var totalCount = await query.CountAsync(ct);
        if (cursor.HasValue)
            query = query.Where(x => x.Id < cursor.Value);
        var rows = await query.OrderByDescending(x => x.Id).Take(pageSize + 1)
            .Select(x => new AdminUserDto(x.Id, x.DisplayName, x.Email, x.CreatedAt, x.LastSeenAt, x.WorkspaceMemberships.Count,
                x.SignupPlatform, x.LastSignInPlatform, x.StayedLocalAt, x.LastActivePlatform)).ToListAsync(ct);
        await RecordAsync(db, "users.list", null, ct);
        var page = Page(rows, pageSize, x => x.Id);
        return new(page.Items, page.NextCursor, totalCount);
    }

    public async Task<AdminUsersSummaryDto> UsersSummaryAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow();
        // Group once so a concurrent registration or deletion cannot split the summary across snapshots.
        var groups = await AdminUserActivityQuery.CountByPlatformAsync(db, now, ct);
        var platforms = AccountPlatforms.All.Select(platform => new AdminPlatformCountDto(
            platform,
            groups.Where(g => (g.SignupPlatform ?? AccountPlatforms.Unknown) == platform).Sum(g => g.TotalUsers),
            groups.Where(g => (g.LastSignInPlatform ?? AccountPlatforms.Unknown) == platform).Sum(g => g.TotalUsers),
            groups.Where(g => (g.LastActivePlatform ?? AccountPlatforms.Unknown) == platform).Sum(g => g.TotalUsers)
        )).ToArray();
        await RecordAsync(db, "users.summary", null, ct);
        return new(groups.Sum(g => g.TotalUsers), groups.Sum(g => g.Active7Days), groups.Sum(g => g.Active30Days),
            now, groups.Sum(g => g.EstablishedActive30Days), groups.Sum(g => g.EstablishedActive7Days), platforms);
    }

    public async Task<bool> UserExistsAsync(int id, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.UserProfiles.AsNoTracking().AnyAsync(x => x.Id == id, ct);
    }

    public async Task<AdminUserDto?> UserAsync(int id, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.UserProfiles.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new AdminUserDto(x.Id, x.DisplayName, x.Email, x.CreatedAt, x.LastSeenAt, x.WorkspaceMemberships.Count,
                x.SignupPlatform, x.LastSignInPlatform, x.StayedLocalAt, x.LastActivePlatform)).SingleOrDefaultAsync(ct);
        await RecordAsync(db, "users.view", id, ct, row == null ? "not-found" : "succeeded");
        return row;
    }

    public async Task<AdminPageDto<AdminWorkspaceDto>> WorkspacesAsync(int id, long? cursor, int pageSize, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.WorkspaceMembers.AsNoTracking().Where(x => x.UserProfileId == id && (!cursor.HasValue || x.Id < cursor.Value))
            .OrderByDescending(x => x.Id).Take(pageSize + 1)
            .Select(x => new { Cursor = x.Id, Value = new AdminWorkspaceDto(x.WorkspaceId, x.Workspace!.Name, x.Role, x.CreatedAt, x.Workspace.ArchivedAt != null) }).ToListAsync(ct);
        await RecordAsync(db, "users.workspaces", id, ct);
        return new(rows.Take(pageSize).Select(x => x.Value).ToList(), rows.Count > pageSize ? rows[pageSize - 1].Cursor : null);
    }

    public async Task<AdminPageDto<AdminFeedbackSummaryDto>> FeedbackAsync(string? status, string? category, int? userProfileId, long? cursor, int pageSize, CancellationToken ct, string? priority = null, string? duplicates = null, long? duplicateOfId = null)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var query = db.UserFeedback.AsNoTracking().Where(x => !cursor.HasValue || x.Id < cursor.Value);
        if (status != null)
            query = query.Where(x => x.Status == status);
        if (category != null)
            query = query.Where(x => x.Category == category);
        if (userProfileId.HasValue)
            query = query.Where(x => x.UserProfileId == userProfileId);
        if (priority is not null)
            query = query.Where(x => x.Priority == priority);
        if (duplicates == "originals")
            query = query.Where(x => x.DuplicateOfId == null);
        if (duplicates == "duplicates")
            query = query.Where(x => x.DuplicateOfId != null);
        if (duplicateOfId.HasValue)
            query = query.Where(x => x.DuplicateOfId == duplicateOfId);
        var rows = await query.OrderByDescending(x => x.Id).Take(pageSize + 1)
            .Select(x => new AdminFeedbackSummaryDto(x.Id, x.UserProfileId, x.Category, x.Message.Length > 180 ? x.Message.Substring(0, 180) : x.Message, x.Status, x.DisplayName, x.ClientKind, x.CreatedAt, x.Priority, x.DuplicateOfId)).ToListAsync(ct);
        await RecordAsync(db, "feedback.list", userProfileId, ct);
        return Page(rows, pageSize, x => x.Id);
    }

    public async Task<AdminPageDto<AppAnnouncementAdminDto>> AnnouncementsAsync(string? status, long? cursor, int pageSize, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow();
        var query = db.AppAnnouncements.AsNoTracking().Where(x => !cursor.HasValue || x.Id < cursor.Value);
        if (db.Database.IsSqlite() && status != null)
        {
            var timestamp = now.ToString("O");
            query = db.AppAnnouncements.FromSqlInterpolated($"""
                SELECT * FROM AppAnnouncements
                WHERE ({status} = 'archived' AND ArchivedAt IS NOT NULL)
                   OR (ArchivedAt IS NULL AND (
                        ({status} = 'scheduled' AND julianday(StartsAt) > julianday({timestamp}))
                     OR ({status} = 'expired' AND julianday(EndsAt) <= julianday({timestamp}))
                     OR ({status} = 'active' AND julianday(StartsAt) <= julianday({timestamp})
                         AND (EndsAt IS NULL OR julianday(EndsAt) > julianday({timestamp})))
                   ))
                """)
                .AsNoTracking()
                .Where(x => !cursor.HasValue || x.Id < cursor.Value);
        }
        else
            query = status switch
            {
                "archived" => query.Where(x => x.ArchivedAt != null),
                "scheduled" => query.Where(x => x.ArchivedAt == null && x.StartsAt > now),
                "expired" => query.Where(x => x.ArchivedAt == null && x.EndsAt != null && x.EndsAt <= now),
                "active" => query.Where(x => x.ArchivedAt == null && x.StartsAt <= now && (x.EndsAt == null || x.EndsAt > now)),
                _ => query
            };
        var rows = await query.OrderByDescending(x => x.Id).Take(pageSize + 1).ToListAsync(ct);
        await RecordAsync(db, "announcements.list", null, ct);
        return Page(rows.Select(MapAnnouncement).ToList(), pageSize, x => x.Id);
    }

    public async Task<AppAnnouncementAdminDto?> AnnouncementAsync(long id, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await db.AppAnnouncements.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        await RecordAsync(db, "announcements.view", id, ct, row == null ? "not-found" : "succeeded");
        return row == null ? null : MapAnnouncement(row);
    }

    public async Task AuditAsync(string action, long? targetId, CancellationToken ct, string outcome = "succeeded")
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await RecordAsync(db, action, targetId, ct, outcome);
    }

    private async Task RecordAsync(KanbanDbContext db, string action, long? id, CancellationToken ct, string outcome = "succeeded")
    {
        AdminAuditPersistence.Add(db, audit, action, id, outcome: outcome);
        await db.SaveChangesAsync(ct);
    }

    private static AdminPageDto<T> Page<T>(List<T> rows, int size, Func<T, long> id) =>
        new(rows.Take(size).ToList(), rows.Count > size ? id(rows[size - 1]) : null);
    private static AppAnnouncementAdminDto MapAnnouncement(AppAnnouncementEntity x) => new()
    {
        Id = x.Id,
        Title = x.Title,
        Body = x.Body,
        Severity = x.Severity,
        Placement = x.Placement,
        Audience = x.Audience,
        StartsAt = x.StartsAt,
        EndsAt = x.EndsAt,
        Dismissible = x.Dismissible,
        ActionText = x.ActionText,
        ActionUrl = x.ActionUrl,
        CreatedAt = x.CreatedAt,
        UpdatedAt = x.UpdatedAt,
        ArchivedAt = x.ArchivedAt,
        CreatedByUserProfileId = x.CreatedByUserProfileId
    };
}
