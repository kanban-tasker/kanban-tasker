using System.Security.Cryptography;
using KanbanTasker.Application.Account;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Api.Auth;

public sealed partial class AppleDeletionReauthorizationGrantService
{
    public async Task<PreparedAppleDeletionAuthorization> PrepareAsync(
        int userProfileId, string sessionKey, string handle, CancellationToken cancellationToken = default)
    {
        if (userProfileId <= 0 || string.IsNullOrWhiteSpace(sessionKey) || sessionKey.Length > 512
            || string.IsNullOrWhiteSpace(handle) || handle.Length > 512)
            throw new AppleDeletionReauthorizationException("Apple deletion reauthorization is required.");

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var now = timeProvider.GetUtcNow();
        var session = await db.UserSessions.AsNoTracking().SingleOrDefaultAsync(item =>
            item.UserProfileId == userProfileId && item.SessionKey == sessionKey, cancellationToken);
        if (session is null || session.RevokedAt is not null || session.ExpiresAt <= now)
            throw new AppleDeletionReauthorizationException("The initiating Kanban session is no longer active.");

        var hash = KanbanAuthService.HashSecret(handle);
        var grant = await db.AppleDeletionReauthorizationGrants.AsNoTracking().SingleOrDefaultAsync(item =>
            item.UserProfileId == userProfileId && item.UserSessionId == session.Id && item.HandleHash == hash, cancellationToken);
        if (grant is null || grant.ConsumedAt is not null || grant.ExpiresAt <= now)
            throw new AppleDeletionReauthorizationException("Apple deletion reauthorization expired or was already used. Sign in with Apple again.");

        try
        {
            var authorization = new AppleDeletionAuthorization(_protector.Unprotect(grant.ProtectedAuthorizationCode),
                grant.AuthorizationCodeClient, new(grant.AppleIssuer, grant.AppleSubject));
            return new(authorization, grant.Id, session.Id, sessionKey);
        }
        catch (CryptographicException)
        {
            // A key outage must not consume the grant before a durable operation can own it.
            throw new AppleDeletionReauthorizationException("Apple deletion reauthorization could not be read. Sign in with Apple again.");
        }
    }
}
