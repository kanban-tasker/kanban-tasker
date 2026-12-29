using KanbanTasker.Application.Billing;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.Extensions.Logging;

namespace KanbanTasker.Application.Admin;

public sealed class AdminQueryService(
    IAdminReadRepository repository,
    IBillingGateway billing,
    ILogger<AdminQueryService> logger)
{
    public Task<AdminUsersPageDto> UsersAsync(
        string? search, int? activeWithinDays, long? cursor, int? size, CancellationToken cancellationToken, int? createdWithinDays = null, int? createdMoreThanDays = null,
        string? signupPlatform = null, string? lastSignInPlatform = null, string? lastActivePlatform = null)
    {
        if (search?.Length > 320)
        {
            throw new ArgumentException("Search cannot exceed 320 characters.");
        }

        if (activeWithinDays is not (null or 7 or 30) || createdWithinDays is not (null or 7 or 30))
        {
            throw new ArgumentException("Activity and registration windows must be 7 or 30 days.");
        }

        if (createdMoreThanDays is not (null or 7 or 30) || (createdMoreThanDays.HasValue && createdWithinDays.HasValue))
            throw new ArgumentException("Use one registration window. The older-account window must be 7 or 30 days.");

        return repository.UsersAsync(search, activeWithinDays, Cursor(cursor), Size(size), cancellationToken, createdWithinDays, createdMoreThanDays,
            Choice(signupPlatform, AccountPlatforms.All), Choice(lastSignInPlatform, AccountPlatforms.All),
            Choice(lastActivePlatform, AccountPlatforms.All));
    }

    public Task<AdminUsersSummaryDto> UsersSummaryAsync(CancellationToken cancellationToken) =>
        repository.UsersSummaryAsync(cancellationToken);

    public async Task<AdminUserDto> UserAsync(int id, CancellationToken cancellationToken) =>
        await repository.UserAsync(id, cancellationToken) ?? throw new KeyNotFoundException("User not found.");

    public async Task<AdminPageDto<AdminWorkspaceDto>> WorkspacesAsync(
        int id, long? cursor, int? size, CancellationToken cancellationToken)
    {
        await RequireUserAsync(id, "users.workspaces", cancellationToken);
        return await repository.WorkspacesAsync(id, Cursor(cursor), Size(size), cancellationToken);
    }

    public Task<AdminPageDto<AdminFeedbackSummaryDto>> FeedbackAsync(
        string? status, string? category, int? userId, long? cursor, int? size, CancellationToken cancellationToken, string? priority = null, string? duplicates = null, long? duplicateOfId = null) =>
        repository.FeedbackAsync(
            Choice(status, ["new", "reviewed", "closed"]),
            Choice(category, ["bug", "feature_request", "billing_account", "question_help", "other"]),
            userId, Cursor(cursor), Size(size), cancellationToken,
            Choice(priority, ["low", "normal", "high", "urgent"]),
            Choice(duplicates, ["originals", "duplicates"]), Cursor(duplicateOfId));

    public Task<AdminPageDto<AppAnnouncementAdminDto>> AnnouncementsAsync(
        string? status, long? cursor, int? size, CancellationToken cancellationToken) =>
        repository.AnnouncementsAsync(
            Choice(status, ["active", "scheduled", "expired", "archived"]),
            Cursor(cursor), Size(size), cancellationToken);

    public async Task<AppAnnouncementAdminDto> AnnouncementAsync(long id, CancellationToken cancellationToken) =>
        await repository.AnnouncementAsync(id, cancellationToken) ??
            throw new KeyNotFoundException("Announcement not found.");

    public Task AuditAsync(string action, long? id, CancellationToken cancellationToken) =>
        repository.AuditAsync(action, id, cancellationToken);

    public async Task<AdminBillingDto> BillingAsync(int id, CancellationToken cancellationToken)
    {
        await RequireUserAsync(id, "users.billing", cancellationToken);
        await repository.AuditAsync("users.billing", id, cancellationToken);
        if (!billing.IsEnabled)
        {
            return new("disabled", null, null, null, null);
        }

        try
        {
            var status = await billing.GetStatusAsync(
                id.ToString(System.Globalization.CultureInfo.InvariantCulture), cancellationToken);
            return new("available", status.PlanCode, status.SubscriptionStatus, status.AccessSource, status.AccessExpiresAt);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning("Admin Billing summary unavailable. ErrorType={ErrorType}", exception.GetType().Name);
            return new("unavailable", null, null, null, null);
        }
    }

    private async Task RequireUserAsync(int id, string action, CancellationToken cancellationToken)
    {
        if (!await repository.UserExistsAsync(id, cancellationToken))
        {
            await repository.AuditAsync(action, id, cancellationToken, "not-found");
            throw new KeyNotFoundException("User not found.");
        }
    }

    private static int Size(int? value) => value switch
    {
        null => 25,
        >= 1 and <= 100 => value.Value,
        _ => throw new ArgumentException("Page size must be between 1 and 100.")
    };

    private static long? Cursor(long? value) => value is null or > 0
        ? value
        : throw new ArgumentException("Cursor must be positive.");

    private static string? Choice(string? value, IReadOnlyList<string> choices)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return choices.Contains(value) ? value : throw new ArgumentException("Invalid filter.");
    }
}
