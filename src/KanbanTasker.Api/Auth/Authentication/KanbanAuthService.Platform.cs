using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Api.Auth;

public sealed partial class KanbanAuthService
{
    // This is a reporting hint only. Keep the existing provider and session kinds intact.
    // Only direct exchanges use a header. Redirects and code redemption keep the original
    // OAuth intent, even if the browser's app connection has expired or changed.
    private string? ReportedPlatform(string? clientKind, bool? isMcpLogin = null)
    {
        var reported = isMcpLogin.HasValue ? null : httpContextAccessor?.HttpContext?.Request.Headers["X-Kanban-Platform"].ToString();
        return clientKind?.Trim().ToLowerInvariant() switch
        {
            AuthClientKinds.WinUi => AccountPlatforms.Windows,
            AuthClientKinds.Android => AccountPlatforms.Android,
            AuthClientKinds.Web => isMcpLogin == true || reported == AccountPlatforms.Mcp ? AccountPlatforms.Mcp : AccountPlatforms.Web,
            // Both Apple apps historically send the same auth kind.
            AuthClientKinds.Ios => reported switch
            {
                AccountPlatforms.Ios => AccountPlatforms.Ios,
                AccountPlatforms.Macos => AccountPlatforms.Macos,
                _ => AccountPlatforms.Apple
            },
            null or "" or "unknown" when reported is AccountPlatforms.Windows or AccountPlatforms.Web
                or AccountPlatforms.Android or AccountPlatforms.Ios or AccountPlatforms.Macos => reported,
            _ => null
        };
    }

    // MCP sign-in intent is a browser connection request. Only delegated workspace activity counts as MCP use.
    private static string SessionPlatform(string platform) =>
        platform == AccountPlatforms.Mcp ? AccountPlatforms.Web : platform;

    internal Task RecordBrowserSignInAsync(KanbanDbContext db, int userId, CancellationToken ct, bool? isMcpLogin = null)
    {
        var platform = ReportedPlatform(AuthClientKinds.Web, isMcpLogin);
        return db.UserProfiles
            .Where(user => user.Id == userId && user.DeletionRequestedAt == null &&
                (user.LastSignInPlatform != platform || user.LastActivePlatform != AccountPlatforms.Web))
            .ExecuteUpdateAsync(update => update
                .SetProperty(user => user.LastSignInPlatform, platform)
                .SetProperty(user => user.LastActivePlatform, AccountPlatforms.Web), ct);
    }

    public async Task<bool> ReportStayLocalAsync(int userId, string sessionKey, CancellationToken ct)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(ct);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, userId, ct);
        await ProfileMutationLock.RequireActiveActorAsync(db, userId, ct);
        var session = await db.UserSessions.AsNoTracking()
            .SingleOrDefaultAsync(s => s.UserProfileId == userId && s.SessionKey == sessionKey, ct);
        if (session is null || session.RevokedAt != null || session.ExpiresAt <= DateTimeOffset.UtcNow ||
            session.ClientKind != AuthClientKinds.WinUi)
            return false;

        // This records a past decision, never the state of a device or permission to use Cloud.
        var now = DateTimeOffset.UtcNow;
        var rows = await db.UserProfiles.Where(u => u.Id == userId && u.DeletionRequestedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(u => u.StayedLocalAt, now), ct);
        await transaction.CommitAsync(ct);
        return rows == 1;
    }
}
