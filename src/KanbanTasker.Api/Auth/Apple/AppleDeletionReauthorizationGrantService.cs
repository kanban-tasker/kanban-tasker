using System.Security.Cryptography;
using KanbanTasker.Application.Account;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Api.Auth;

public sealed partial class AppleDeletionReauthorizationGrantService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IDataProtectionProvider dataProtectionProvider,
    TimeProvider timeProvider) : IAppleDeletionReauthorizationGrantService, IPreparedAppleDeletionReauthorizationService
{
    private const string Provider = "apple";
    private const string AuthorizationCodeClient = "web";
    private const int CleanupScanLimit = 256;
    private const int CleanupDeleteLimit = 100;
    private readonly IDataProtector _protector = dataProtectionProvider.CreateProtector(
        "KanbanTasker.AppleDeletionReauthorizationGrant.v1");

    public async Task<string> CreateAsync(
        int userProfileId,
        int userSessionId,
        string appleIssuer,
        string appleSubject,
        string authorizationCode,
        CancellationToken cancellationToken = default)
    {
        if (userProfileId <= 0 ||
            userSessionId <= 0 ||
            string.IsNullOrWhiteSpace(appleIssuer) ||
            string.IsNullOrWhiteSpace(appleSubject) ||
            string.IsNullOrWhiteSpace(authorizationCode) ||
            authorizationCode.Length > 3072)
        {
            throw new AppleDeletionReauthorizationException("Apple deletion reauthorization was incomplete.");
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var isLinkedIdentity = await db.UserIdentities.AsNoTracking().AnyAsync(
            identity => identity.UserProfileId == userProfileId &&
                        identity.Provider == Provider &&
                        identity.Issuer == appleIssuer &&
                        identity.Subject == appleSubject,
            cancellationToken);
        if (!isLinkedIdentity)
        {
            throw new AppleDeletionReauthorizationException(
                "Sign in with the Apple identity already linked to this Kanban account.");
        }

        var now = timeProvider.GetUtcNow();
        var initiatingSession = await db.UserSessions.AsNoTracking().SingleOrDefaultAsync(
            session => session.Id == userSessionId && session.UserProfileId == userProfileId,
            cancellationToken);
        if (initiatingSession == null ||
            initiatingSession.RevokedAt != null ||
            initiatingSession.ExpiresAt <= now)
        {
            throw new AppleDeletionReauthorizationException(
                "The Kanban session that started Apple deletion reauthorization is no longer active.");
        }

        await CleanupStaleGrantsAsync(db, now, cancellationToken);
        var handle = CreateRandomToken();
        db.AppleDeletionReauthorizationGrants.Add(new AppleDeletionReauthorizationGrantEntity
        {
            HandleHash = KanbanAuthService.HashSecret(handle),
            UserProfileId = userProfileId,
            UserSessionId = userSessionId,
            ProtectedAuthorizationCode = _protector.Protect(authorizationCode),
            AuthorizationCodeClient = AuthorizationCodeClient,
            AppleIssuer = appleIssuer,
            AppleSubject = appleSubject,
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(5)
        });
        await db.SaveChangesAsync(cancellationToken);
        return handle;
    }

    public async Task<AppleDeletionAuthorization> ConsumeAsync(
        int userProfileId,
        string sessionKey,
        string handle,
        CancellationToken cancellationToken = default)
    {
        if (userProfileId <= 0 ||
            string.IsNullOrWhiteSpace(sessionKey) ||
            sessionKey.Length > 512 ||
            string.IsNullOrWhiteSpace(handle) ||
            handle.Length > 512)
        {
            throw new AppleDeletionReauthorizationException("Apple deletion reauthorization is required.");
        }

        var now = timeProvider.GetUtcNow();
        var handleHash = KanbanAuthService.HashSecret(handle);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await CleanupStaleGrantsAsync(db, now, cancellationToken);

        var currentSession = await db.UserSessions.AsNoTracking().SingleOrDefaultAsync(
            session => session.SessionKey == sessionKey && session.UserProfileId == userProfileId,
            cancellationToken);
        if (currentSession == null ||
            currentSession.RevokedAt != null ||
            currentSession.ExpiresAt <= now)
        {
            throw new AppleDeletionReauthorizationException(
                "The Kanban session that started Apple deletion reauthorization is no longer active.");
        }

        var grant = await db.AppleDeletionReauthorizationGrants.AsNoTracking().SingleOrDefaultAsync(
            item => item.HandleHash == handleHash &&
                    item.UserProfileId == userProfileId &&
                    item.UserSessionId == currentSession.Id,
            cancellationToken);
        if (grant == null || grant.ConsumedAt != null || grant.ExpiresAt <= now)
        {
            throw new AppleDeletionReauthorizationException(
                "Apple deletion reauthorization expired or was already used. Sign in with Apple again.");
        }

        var claimed = await db.AppleDeletionReauthorizationGrants
            .Where(item => item.Id == grant.Id &&
                           item.UserProfileId == userProfileId &&
                           item.UserSessionId == currentSession.Id &&
                           item.ConsumedAt == null &&
                           db.UserSessions.Any(session =>
                               session.Id == item.UserSessionId &&
                               session.UserProfileId == userProfileId &&
                               session.SessionKey == sessionKey &&
                               session.RevokedAt == null))
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(item => item.ConsumedAt, now),
                cancellationToken);
        if (claimed != 1)
        {
            throw new AppleDeletionReauthorizationException(
                "Apple deletion reauthorization expired or was already used. Sign in with Apple again.");
        }

        try
        {
            return new AppleDeletionAuthorization(
                _protector.Unprotect(grant.ProtectedAuthorizationCode),
                grant.AuthorizationCodeClient,
                new AppleTokenRevocationIdentity(grant.AppleIssuer, grant.AppleSubject));
        }
        catch (CryptographicException)
        {
            throw new AppleDeletionReauthorizationException(
                "Apple deletion reauthorization could not be read. Sign in with Apple again.");
        }
    }

    private static async Task CleanupStaleGrantsAsync(
        KanbanDbContext db,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var candidates = await db.AppleDeletionReauthorizationGrants
            .AsNoTracking()
            .OrderBy(grant => grant.Id)
            .Select(grant => new
            {
                grant.Id,
                grant.ExpiresAt,
                grant.ConsumedAt
            })
            .Take(CleanupScanLimit)
            .ToListAsync(cancellationToken);
        var staleIds = candidates
            .Where(grant => grant.ConsumedAt != null || grant.ExpiresAt <= now)
            .Take(CleanupDeleteLimit)
            .Select(grant => grant.Id)
            .ToArray();
        if (staleIds.Length == 0)
        {
            return;
        }

        await db.AppleDeletionReauthorizationGrants
            .Where(grant => staleIds.Contains(grant.Id))
            .ExecuteDeleteAsync(cancellationToken);
    }

    private static string CreateRandomToken() =>
        WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
}
