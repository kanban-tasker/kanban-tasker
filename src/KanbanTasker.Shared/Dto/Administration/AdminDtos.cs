namespace KanbanTasker.Shared.Dto;

public sealed record AdminPageDto<T>(IReadOnlyList<T> Items, long? NextCursor);
public sealed record AdminUsersPageDto(IReadOnlyList<AdminUserDto> Items, long? NextCursor, int TotalCount);
public sealed record AdminUsersSummaryDto(
    int TotalUsers,
    int Active7Days,
    int Active30Days,
    DateTimeOffset CalculatedAt,
    int EstablishedActive30Days = 0,
    int EstablishedActive7Days = 0,
    IReadOnlyList<AdminPlatformCountDto>? PlatformCounts = null);
public sealed record AdminPlatformCountDto(string Platform, int SignupCount, int LastSignInCount, int LastActiveCount = 0);
public sealed record AdminActorDto(string TenantId, string ObjectId, string CorrelationId);
public sealed record AdminUserDto(int Id, string DisplayName, string Email, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, int WorkspaceCount,
    string? SignupPlatform = null, string? LastSignInPlatform = null, DateTimeOffset? StayedLocalAt = null,
    string? LastActivePlatform = null);
public sealed record AdminWorkspaceDto(int Id, string Name, string Role, DateTimeOffset JoinedAt, bool Archived);
public sealed record AdminBillingDto(string State, string? PlanCode, string? SubscriptionStatus, string? AccessSource, DateTimeOffset? AccessExpiresAt);
public sealed record AdminFeedbackSummaryDto(long Id, int UserProfileId, string Category, string Message, string Status, string DisplayName, string ClientKind, DateTimeOffset CreatedAt, string Priority = "normal", long? DuplicateOfId = null);
