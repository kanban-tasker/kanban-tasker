using System.Security.Cryptography;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace KanbanTasker.Api.Auth;

public sealed class IdentityReauthorizationService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    TimeProvider timeProvider)
{
    private static readonly TimeSpan GrantLifetime = TimeSpan.FromMinutes(5);
    private const int CleanupScanLimit = 200;
    private const int CleanupDeleteLimit = 100;

    public async Task<IdentityReauthorizationGrantDto> CreateAsync(
        int userProfileId,
        string sessionKey,
        int targetIdentityId,
        VerifiedProviderIdentity verifiedIdentity,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var session = await db.UserSessions.AsNoTracking().SingleOrDefaultAsync(
            item => item.UserProfileId == userProfileId && item.SessionKey == sessionKey,
            cancellationToken);
        if (session == null || session.RevokedAt != null || session.ExpiresAt <= now)
        {
            throw new IdentityReauthorizationException(
                "identity_reauthentication_invalid",
                "The current session is no longer active.");
        }

        var identities = await db.UserIdentities
            .Where(item => item.UserProfileId == userProfileId)
            .ToListAsync(cancellationToken);
        var target = identities.SingleOrDefault(item => item.Id == targetIdentityId);
        if (target == null)
        {
            throw new KeyNotFoundException("Sign-in method was not found.");
        }

        if (identities.Count <= 1)
        {
            throw new IdentityReauthorizationException(
                "last_identity",
                "Add another sign-in method before removing this one.");
        }

        var verifier = identities.SingleOrDefault(item =>
            item.Provider == verifiedIdentity.Provider &&
            item.Issuer == verifiedIdentity.Issuer &&
            item.Subject == verifiedIdentity.Subject);
        if (verifier == null || verifier.Id == target.Id)
        {
            throw new IdentityReauthorizationException(
                "identity_reauthentication_wrong_identity",
                "Verify with a different linked sign-in method before removing this one.");
        }

        var handle = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        var expiresAt = now.Add(GrantLifetime);
        db.IdentityReauthorizationGrants.Add(new IdentityReauthorizationGrantEntity
        {
            HandleHash = KanbanAuthService.HashSecret(handle),
            UserProfileId = userProfileId,
            InitiatingUserSessionId = session.Id,
            TargetUserIdentityId = target.Id,
            VerifiedUserIdentityId = verifier.Id,
            CreatedAt = now,
            ExpiresAt = expiresAt
        });

        await CleanupAsync(db, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new IdentityReauthorizationGrantDto
        {
            ReauthorizationGrant = handle,
            ExpiresAt = expiresAt,
            VerifiedIdentityId = verifier.Id
        };
    }

    private static async Task CleanupAsync(
        KanbanDbContext db,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var candidates = await db.IdentityReauthorizationGrants
            .AsNoTracking()
            .OrderBy(item => item.Id)
            .Select(item => new { item.Id, item.ExpiresAt, item.ConsumedAt })
            .Take(CleanupScanLimit)
            .ToListAsync(cancellationToken);
        var consumedCutoff = now.AddDays(-1);
        var staleIds = candidates
            .Where(item => item.ExpiresAt <= now || (item.ConsumedAt != null && item.ConsumedAt < consumedCutoff))
            .Take(CleanupDeleteLimit)
            .Select(item => item.Id)
            .ToArray();
        if (staleIds.Length == 0)
        {
            return;
        }

        await db.IdentityReauthorizationGrants
            .Where(item => staleIds.Contains(item.Id))
            .ExecuteDeleteAsync(cancellationToken);
    }
}
