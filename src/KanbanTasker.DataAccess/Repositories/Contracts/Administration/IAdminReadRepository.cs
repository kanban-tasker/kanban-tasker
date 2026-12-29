using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IAdminAuditContext
{
    AdminActorDto? Current
    {
        get;
    }
}

public interface IAdminReadRepository
{
    Task<AdminUsersPageDto> UsersAsync(string? search, int? activeWithinDays, long? cursor, int pageSize, CancellationToken ct, int? createdWithinDays = null, int? createdMoreThanDays = null,
        string? signupPlatform = null, string? lastSignInPlatform = null, string? lastActivePlatform = null);
    Task<AdminUsersSummaryDto> UsersSummaryAsync(CancellationToken ct);
    Task<bool> UserExistsAsync(int id, CancellationToken ct);
    Task<AdminUserDto?> UserAsync(int id, CancellationToken ct);
    Task<AdminPageDto<AdminWorkspaceDto>> WorkspacesAsync(int id, long? cursor, int pageSize, CancellationToken ct);
    Task<AdminPageDto<AdminFeedbackSummaryDto>> FeedbackAsync(string? status, string? category, int? userProfileId, long? cursor, int pageSize, CancellationToken ct, string? priority = null, string? duplicates = null, long? duplicateOfId = null);
    Task<AdminPageDto<AppAnnouncementAdminDto>> AnnouncementsAsync(string? status, long? cursor, int pageSize, CancellationToken ct);
    Task<AppAnnouncementAdminDto?> AnnouncementAsync(long id, CancellationToken ct);
    Task AuditAsync(string action, long? targetId, CancellationToken ct, string outcome = "succeeded");
}
