using System.Security.Cryptography;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Auth;

public sealed class BrowserSessionService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    KanbanAuthService authService,
    EnvironmentAccessPolicy environmentAccessPolicy,
    IOptions<BrowserSessionOptions> options)
{
    public async Task<BrowserSessionGrant> CreateAsync(
        int userProfileId,
        CancellationToken cancellationToken = default,
        int? userIdentityId = null)
    {
        await environmentAccessPolicy.EnsureProfileAllowedAsync(userProfileId, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, userProfileId, cancellationToken);
        await KanbanAuthService.RequireSessionIdentityAsync(db, userProfileId, userIdentityId, cancellationToken);
        await authService.RecordBrowserSignInAsync(db, userProfileId, cancellationToken);
        var grant = CreateTrackedSession(db, userProfileId, userIdentityId);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await CompleteGrantAsync(grant, cancellationToken);
    }

    public async Task<BrowserSessionGrant> ExchangeLoginCodeAsync(
        string code,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new UnauthorizedAccessException("Login code is required.");
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var hash = KanbanAuthService.HashSecret(code);
        var loginCode = await db.AuthLoginCodes
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.CodeHash == hash, cancellationToken);
        if (loginCode == null ||
            loginCode.ConsumedAt != null ||
            loginCode.ExpiresAt <= now ||
            !loginCode.ClientKind.Equals("web", StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Login code expired.");
        }

        await environmentAccessPolicy.EnsureProfileAllowedAsync(loginCode.UserProfileId, cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, loginCode.UserProfileId, cancellationToken);
        await KanbanAuthService.RequireSessionIdentityAsync(db, loginCode.UserProfileId, loginCode.UserIdentityId, cancellationToken);
        now = DateTimeOffset.UtcNow;
        if (loginCode.ExpiresAt <= now) throw new UnauthorizedAccessException("Login code expired.");

        var claimed = await db.AuthLoginCodes
            .Where(item => item.CodeHash == hash && item.ConsumedAt == null && item.ClientKind == "web")
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ConsumedAt, now), cancellationToken);
        if (claimed != 1)
        {
            throw new UnauthorizedAccessException("Login code expired.");
        }

        await authService.RecordBrowserSignInAsync(db, loginCode.UserProfileId, cancellationToken,
            isMcpLogin: loginCode.IsMcpLogin == true);
        var grant = CreateTrackedSession(db, loginCode.UserProfileId, loginCode.UserIdentityId, now);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await CompleteGrantAsync(grant, cancellationToken);
    }

    public async Task<BrowserSessionGrant> MigrateLegacyAsync(
        string refreshToken,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            throw new UnauthorizedAccessException("Refresh token is required.");
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var hash = KanbanAuthService.HashSecret(refreshToken);
        var legacy = await db.UserSessions
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.RefreshTokenHash == hash, cancellationToken);
        if (legacy == null ||
            legacy.RevokedAt != null ||
            legacy.ExpiresAt <= now ||
            !legacy.ClientKind.Equals("web", StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Legacy browser session expired.");
        }

        await environmentAccessPolicy.EnsureProfileAllowedAsync(legacy.UserProfileId, cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, legacy.UserProfileId, cancellationToken);
        await KanbanAuthService.RequireSessionIdentityAsync(db, legacy.UserProfileId, legacy.UserIdentityId, cancellationToken);
        now = DateTimeOffset.UtcNow;
        if (legacy.ExpiresAt <= now) throw new UnauthorizedAccessException("Legacy browser session expired.");

        var claimed = await db.UserSessions
            .Where(item => item.RefreshTokenHash == hash &&
                           item.RevokedAt == null &&
                           item.ClientKind == "web")
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.RevokedAt, now)
                .SetProperty(item => item.LastUsedAt, now), cancellationToken);
        if (claimed != 1)
        {
            throw new UnauthorizedAccessException("Legacy browser session expired.");
        }

        var grant = CreateTrackedSession(db, legacy.UserProfileId, legacy.UserIdentityId, now);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await CompleteGrantAsync(grant, cancellationToken);
    }

    public async Task<BrowserSessionValidation?> ValidateAsync(
        string secret,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            return null;
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var hash = KanbanAuthService.HashSecret(secret);
        var session = await db.UserSessions.SingleOrDefaultAsync(
            item => item.RefreshTokenHash == hash && item.ClientKind == BrowserSessionOptions.ClientKind,
            cancellationToken);
        if (session == null || session.RevokedAt != null)
        {
            return null;
        }

        var observedAt = DateTimeOffset.UtcNow;
        var observedAbsoluteExpiry = GetAbsoluteExpiry(session.CreatedAt);
        var touchInterval = TimeSpan.FromHours(Math.Clamp(options.Value.ActivityTouchHours, 1, 168));
        if (session.ExpiresAt > observedAt && observedAbsoluteExpiry > observedAt && observedAt - session.LastUsedAt < touchInterval)
            return new(session.UserProfileId, session.SessionKey, session.ExpiresAt, observedAbsoluteExpiry, false);

        // Ordinary validation stays read-only. Only a persisted touch/expiry needs
        // to serialize with account deletion and identity/session revocation.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await ProfileMutationLock.AcquireAsync(db, session.UserProfileId, cancellationToken)) return null;
        db.ChangeTracker.Clear();
        session = await db.UserSessions.SingleOrDefaultAsync(
            item => item.RefreshTokenHash == hash && item.ClientKind == BrowserSessionOptions.ClientKind, cancellationToken);
        if (session == null || session.RevokedAt != null) return null;

        var now = DateTimeOffset.UtcNow;
        var absoluteExpiresAt = GetAbsoluteExpiry(session.CreatedAt);
        if (session.ExpiresAt <= now || absoluteExpiresAt <= now)
        {
            session.RevokedAt ??= now;
            session.LastUsedAt = now;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        var touched = now - session.LastUsedAt >= TimeSpan.FromHours(Math.Clamp(options.Value.ActivityTouchHours, 1, 168));
        if (touched)
        {
            session.LastUsedAt = now;
            session.ExpiresAt = Min(now.AddDays(Math.Clamp(options.Value.IdleDays, 1, 180)), absoluteExpiresAt);
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new BrowserSessionValidation(
            session.UserProfileId,
            session.SessionKey,
            session.ExpiresAt,
            absoluteExpiresAt,
            touched);
    }

    public async Task RevokeAsync(string sessionKey, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var session = await db.UserSessions.SingleOrDefaultAsync(
            item => item.SessionKey == sessionKey && item.ClientKind == BrowserSessionOptions.ClientKind,
            cancellationToken);
        if (session != null && session.RevokedAt == null)
        {
            session.RevokedAt = DateTimeOffset.UtcNow;
            session.LastUsedAt = session.RevokedAt.Value;
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private BrowserSessionGrantSeed CreateTrackedSession(
        KanbanDbContext db,
        int userProfileId,
        int? userIdentityId,
        DateTimeOffset? timestamp = null)
    {
        var now = timestamp ?? DateTimeOffset.UtcNow;
        var secret = CreateSecret();
        var absoluteExpiresAt = GetAbsoluteExpiry(now);
        var expiresAt = Min(now.AddDays(Math.Clamp(options.Value.IdleDays, 1, 180)), absoluteExpiresAt);
        var session = new UserSessionEntity
        {
            UserProfileId = userProfileId,
            UserIdentityId = userIdentityId,
            SessionKey = Guid.NewGuid().ToString("N"),
            RefreshTokenHash = KanbanAuthService.HashSecret(secret),
            ClientKind = BrowserSessionOptions.ClientKind,
            DeviceName = "Web browser",
            CreatedAt = now,
            LastUsedAt = now,
            ExpiresAt = expiresAt
        };
        db.UserSessions.Add(session);
        return new BrowserSessionGrantSeed(secret, session);
    }

    private async Task<BrowserSessionGrant> CompleteGrantAsync(
        BrowserSessionGrantSeed seed,
        CancellationToken cancellationToken)
    {
        var user = await authService.GetUserAsync(
            seed.Session.UserProfileId,
            cancellationToken,
            seed.Session.SessionKey);
        return new BrowserSessionGrant(
            seed.Secret,
            seed.Session.SessionKey,
            seed.Session.ExpiresAt,
            GetAbsoluteExpiry(seed.Session.CreatedAt),
            user);
    }

    private DateTimeOffset GetAbsoluteExpiry(DateTimeOffset createdAt) =>
        createdAt.AddDays(Math.Clamp(options.Value.AbsoluteDays, 1, 365));

    private static DateTimeOffset Min(DateTimeOffset left, DateTimeOffset right) => left <= right ? left : right;

    private static string CreateSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(48)).ToLowerInvariant();

    private sealed record BrowserSessionGrantSeed(string Secret, UserSessionEntity Session);
}

public sealed record BrowserSessionGrant(
    string Secret,
    string SessionKey,
    DateTimeOffset ExpiresAt,
    DateTimeOffset AbsoluteExpiresAt,
    AuthUserDto User);

public sealed record BrowserSessionValidation(
    int UserProfileId,
    string SessionKey,
    DateTimeOffset ExpiresAt,
    DateTimeOffset AbsoluteExpiresAt,
    bool CookieShouldBeRefreshed);
