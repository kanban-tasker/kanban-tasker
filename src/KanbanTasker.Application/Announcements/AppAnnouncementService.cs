using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.DataAccess.Repositories.Ef;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Application.Announcements;

public sealed class AppAnnouncementService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IWorkspaceProvisioningService workspaceProvisioningService,
    ICurrentUserAccessor currentUserAccessor,
    IBillingGateway billingGateway,
    TimeProvider timeProvider,
    IOptions<AppAnnouncementOptions> options,
    ILogger<AppAnnouncementService> logger, IAdminAuditContext? audit = null) : IAppAnnouncementService
{
    private const string SeverityInfo = "info";
    private const string SeverityWarning = "warning";
    private const string SeverityCritical = "critical";
    private const string PlacementBanner = "banner";
    private const string AudienceAll = "all";
    private const string AudienceFree = "free";
    // Persisted and wire-compatible key for non-free plans, including independent catalogs.
    private const string AudiencePersonal = "personal";

    public async Task<IReadOnlyList<AppAnnouncementDto>> GetActiveAsync(CancellationToken cancellationToken = default)
    {
        var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
        var audiences = await ResolveAudiencesAsync(userProfileId, cancellationToken);
        var includeAll = audiences.Contains(AudienceAll);
        var includeFree = audiences.Contains(AudienceFree);
        var includePersonal = audiences.Contains(AudiencePersonal);
        var now = timeProvider.GetUtcNow();

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var dismissedIds = await db.AppAnnouncementDismissals.AsNoTracking()
            .Where(dismissal => dismissal.UserProfileId == userProfileId)
            .Select(dismissal => dismissal.AnnouncementId)
            .ToListAsync(cancellationToken);
        var dismissedIdSet = dismissedIds.ToHashSet();

        var announcements = await db.AppAnnouncements.AsNoTracking()
            .Where(announcement =>
                announcement.Placement == PlacementBanner &&
                announcement.ArchivedAt == null &&
                ((includeAll && announcement.Audience == AudienceAll) ||
                 (includeFree && announcement.Audience == AudienceFree) ||
                 (includePersonal && announcement.Audience == AudiencePersonal)))
            .ToListAsync(cancellationToken);

        return announcements
            .Where(announcement =>
                announcement.StartsAt <= now &&
                (announcement.EndsAt == null || announcement.EndsAt > now) &&
                !dismissedIdSet.Contains(announcement.Id))
            .OrderBy(announcement => SeverityRank(announcement.Severity))
            .ThenByDescending(announcement => announcement.StartsAt)
            .ThenByDescending(announcement => announcement.Id)
            .Select(ToDto)
            .ToList();
    }

    public async Task DismissAsync(long announcementId, CancellationToken cancellationToken = default)
    {
        var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
        var now = timeProvider.GetUtcNow();

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var announcement = await db.AppAnnouncements
            .SingleOrDefaultAsync(item => item.Id == announcementId, cancellationToken);
        if (announcement == null)
        {
            throw new KeyNotFoundException("Announcement not found.");
        }

        if (!announcement.Dismissible)
        {
            throw new InvalidOperationException("Announcement is not dismissible.");
        }

        var existing = await db.AppAnnouncementDismissals
            .SingleOrDefaultAsync(
                dismissal => dismissal.AnnouncementId == announcementId &&
                             dismissal.UserProfileId == userProfileId,
                cancellationToken);
        if (existing == null)
        {
            db.AppAnnouncementDismissals.Add(new AppAnnouncementDismissalEntity
            {
                AnnouncementId = announcementId,
                UserProfileId = userProfileId,
                DismissedAt = now
            });
        }
        else
        {
            existing.DismissedAt = now;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AppAnnouncementAdminDto>> GetAdminListAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = db.AppAnnouncements.AsNoTracking();
        List<AppAnnouncementEntity> announcements;
        if (db.Database.IsSqlite())
        {
            // SQLite cannot order DateTimeOffset. This method already returns every row,
            // so sort the list in place to compare UTC instants at full tick precision.
            announcements = await query.ToListAsync(cancellationToken);
            announcements.Sort(static (left, right) =>
            {
                var byTime = right.CreatedAt.CompareTo(left.CreatedAt);
                return byTime != 0 ? byTime : right.Id.CompareTo(left.Id);
            });
        }
        else
        {
            announcements = await query
                .OrderByDescending(announcement => announcement.CreatedAt)
                .ThenByDescending(announcement => announcement.Id)
                .ToListAsync(cancellationToken);
        }

        AdminAuditPersistence.Add(db, audit, "announcements.list");
        await db.SaveChangesAsync(cancellationToken);
        return announcements.Select(ToAdminDto).ToList();
    }

    public async Task<AppAnnouncementAdminDto> CreateAsync(
        CreateAppAnnouncementRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var authorProfileId = audit?.Current is null ? currentUserAccessor.GetCurrentUser().UserProfileId : null;
        var normalized = Normalize(request, now);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = new AppAnnouncementEntity
        {
            Title = normalized.Title,
            Body = normalized.Body,
            Severity = normalized.Severity,
            Placement = normalized.Placement,
            Audience = normalized.Audience,
            StartsAt = normalized.StartsAt,
            EndsAt = normalized.EndsAt,
            Dismissible = normalized.Dismissible,
            ActionText = normalized.ActionText,
            ActionUrl = normalized.ActionUrl,
            CreatedAt = now,
            CreatedByUserProfileId = authorProfileId
        };

        db.AppAnnouncements.Add(entity);
        AdminAuditPersistence.Add(db, audit, "announcements.create", announcement: entity);
        await db.SaveChangesAsync(cancellationToken);
        return ToAdminDto(entity);
    }

    public async Task<AppAnnouncementAdminDto> UpdateAsync(
        long announcementId,
        UpdateAppAnnouncementRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.AppAnnouncements
            .SingleOrDefaultAsync(announcement => announcement.Id == announcementId, cancellationToken);
        if (entity == null)
        {
            throw new KeyNotFoundException("Announcement not found.");
        }

        var normalized = Normalize(entity, request);
        entity.Title = normalized.Title;
        entity.Body = normalized.Body;
        entity.Severity = normalized.Severity;
        entity.Placement = normalized.Placement;
        entity.Audience = normalized.Audience;
        entity.StartsAt = normalized.StartsAt;
        entity.EndsAt = normalized.EndsAt;
        entity.Dismissible = normalized.Dismissible;
        entity.ActionText = normalized.ActionText;
        entity.ActionUrl = normalized.ActionUrl;
        entity.UpdatedAt = now;
        AdminAuditPersistence.Add(db, audit, "announcements.update", entity.Id);

        await db.SaveChangesAsync(cancellationToken);
        return ToAdminDto(entity);
    }

    public async Task<AppAnnouncementAdminDto> ArchiveAsync(long announcementId, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.AppAnnouncements
            .SingleOrDefaultAsync(announcement => announcement.Id == announcementId, cancellationToken);
        if (entity == null)
        {
            throw new KeyNotFoundException("Announcement not found.");
        }

        entity.ArchivedAt ??= now;
        AdminAuditPersistence.Add(db, audit, "announcements.archive", entity.Id);
        entity.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        return ToAdminDto(entity);
    }

    private async Task<HashSet<string>> ResolveAudiencesAsync(int userProfileId, CancellationToken cancellationToken)
    {
        var audiences = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AudienceAll };
        if (!billingGateway.IsEnabled)
        {
            return audiences;
        }

        try
        {
            var status = await billingGateway.GetStatusAsync(userProfileId.ToString(), cancellationToken);
            var planCode = status.PlanCode;
            if (!string.IsNullOrWhiteSpace(planCode) &&
                !string.Equals(planCode, AudienceFree, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(planCode, "disabled", StringComparison.OrdinalIgnoreCase))
            {
                audiences.Add(AudiencePersonal);
            }
            else
            {
                audiences.Add(AudienceFree);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Could not resolve the Billing audience for app announcements. ErrorType={ErrorType}",
                ex.GetType().FullName);
        }

        return audiences;
    }

    private NormalizedAnnouncement Normalize(CreateAppAnnouncementRequestDto request, DateTimeOffset now) =>
        Normalize(
            request.Title,
            request.Body,
            request.Severity,
            request.Placement,
            request.Audience,
            request.StartsAt ?? now,
            request.EndsAt,
            request.Dismissible,
            request.ActionText,
            request.ActionUrl);

    private NormalizedAnnouncement Normalize(AppAnnouncementEntity existing, UpdateAppAnnouncementRequestDto request) =>
        Normalize(
            request.Title ?? existing.Title,
            request.Body ?? existing.Body,
            request.Severity ?? existing.Severity,
            request.Placement ?? existing.Placement,
            request.Audience ?? existing.Audience,
            request.StartsAt ?? existing.StartsAt,
            request.HasEndsAt ? request.EndsAt : existing.EndsAt,
            request.Dismissible ?? existing.Dismissible,
            request.HasActionText ? request.ActionText : existing.ActionText,
            request.HasActionUrl ? request.ActionUrl : existing.ActionUrl,
            existing.Audience);

    private NormalizedAnnouncement Normalize(
        string title,
        string body,
        string severity,
        string placement,
        string audience,
        DateTimeOffset startsAt,
        DateTimeOffset? endsAt,
        bool dismissible,
        string? actionText,
        string? actionUrl,
        string? existingAudience = null)
    {
        title = NormalizeRequired(title, "Announcement title", 160);
        body = NormalizeRequired(body, "Announcement body", 2000);
        severity = NormalizeChoice(severity, "severity", [SeverityInfo, SeverityWarning, SeverityCritical]);
        placement = NormalizeChoice(placement, "placement", [PlacementBanner]);
        audience = NormalizeChoice(audience, "audience", [AudienceAll, AudienceFree, AudiencePersonal]);
        // Keep existing targets dormant while Billing is off. Editing a banner must
        // never silently widen its audience to everyone.
        if (!billingGateway.IsEnabled && audience != AudienceAll && audience != existingAudience)
        {
            throw new ArgumentException("Choose Everyone as the audience while Billing is disabled.");
        }

        actionText = NormalizeOptional(actionText, 80);
        actionUrl = NormalizeOptional(actionUrl, 500);
        ValidateAction(actionText, actionUrl);

        startsAt = startsAt.ToUniversalTime();
        endsAt = endsAt?.ToUniversalTime();
        if (endsAt <= startsAt)
        {
            throw new ArgumentException("Announcement end time must be after the start time.");
        }

        return new NormalizedAnnouncement(
            title,
            body,
            severity,
            placement,
            audience,
            startsAt,
            endsAt,
            dismissible,
            actionText,
            actionUrl);
    }

    private void ValidateAction(string? actionText, string? actionUrl)
    {
        if (string.IsNullOrWhiteSpace(actionText) != string.IsNullOrWhiteSpace(actionUrl))
        {
            throw new ArgumentException("Announcement action text and URL must be provided together.");
        }

        if (string.IsNullOrWhiteSpace(actionUrl))
        {
            return;
        }

        if (!Uri.TryCreate(actionUrl, UriKind.Absolute, out var uri))
        {
            throw new ArgumentException("Announcement action URL must be absolute.");
        }

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (options.Value.AllowLocalHttpActionUrls &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(uri.Host, "::1", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        throw new ArgumentException("Announcement action URL must use https.");
    }

    private static string NormalizeRequired(string value, string name, int maxLength)
    {
        var normalized = value.Trim();
        if (normalized.Length == 0)
        {
            throw new ArgumentException($"{name} is required.");
        }

        if (normalized.Length > maxLength)
        {
            throw new ArgumentException($"{name} cannot exceed {maxLength} characters.");
        }

        return normalized;
    }

    private static string? NormalizeOptional(string? value, int maxLength)
    {
        var normalized = value?.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return null;
        }

        if (normalized.Length > maxLength)
        {
            throw new ArgumentException($"Announcement action value cannot exceed {maxLength} characters.");
        }

        return normalized;
    }

    private static string NormalizeChoice(string value, string name, string[] allowed)
    {
        var normalized = value.Trim().ToLowerInvariant();
        if (!allowed.Contains(normalized, StringComparer.Ordinal))
        {
            throw new ArgumentException($"Invalid announcement {name}.");
        }

        return normalized;
    }

    private static int SeverityRank(string severity) => severity switch
    {
        SeverityCritical => 0,
        SeverityWarning => 1,
        _ => 2
    };

    private static AppAnnouncementDto ToDto(AppAnnouncementEntity entity) => new()
    {
        Id = entity.Id,
        Title = entity.Title,
        Body = entity.Body,
        Severity = entity.Severity,
        Placement = entity.Placement,
        Audience = entity.Audience,
        StartsAt = entity.StartsAt,
        EndsAt = entity.EndsAt,
        Dismissible = entity.Dismissible,
        ActionText = entity.ActionText,
        ActionUrl = entity.ActionUrl,
        CreatedAt = entity.CreatedAt,
        UpdatedAt = entity.UpdatedAt
    };

    private static AppAnnouncementAdminDto ToAdminDto(AppAnnouncementEntity entity) => new()
    {
        Id = entity.Id,
        Title = entity.Title,
        Body = entity.Body,
        Severity = entity.Severity,
        Placement = entity.Placement,
        Audience = entity.Audience,
        StartsAt = entity.StartsAt,
        EndsAt = entity.EndsAt,
        Dismissible = entity.Dismissible,
        ActionText = entity.ActionText,
        ActionUrl = entity.ActionUrl,
        CreatedAt = entity.CreatedAt,
        UpdatedAt = entity.UpdatedAt,
        ArchivedAt = entity.ArchivedAt,
        CreatedByUserProfileId = entity.CreatedByUserProfileId
    };

    private sealed record NormalizedAnnouncement(
        string Title,
        string Body,
        string Severity,
        string Placement,
        string Audience,
        DateTimeOffset StartsAt,
        DateTimeOffset? EndsAt,
        bool Dismissible,
        string? ActionText,
        string? ActionUrl);
}
