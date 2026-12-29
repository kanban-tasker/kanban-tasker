using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using KanbanTasker.Api.Diagnostics;
using KanbanTasker.Application.Email;
using KanbanTasker.Application.Security;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace KanbanTasker.Api.Auth;

public sealed partial class KanbanAuthService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IOptions<KanbanTokenOptions> tokenOptions,
    ITransactionalEmailOutbox transactionalEmailOutbox,
    IAccountSecurityRequestContextAccessor accountSecurityRequestContextAccessor,
    IAccountSecurityAuditWriter accountSecurityAuditWriter,
    IApiAbuseEventLogger abuseEventLogger,
    EnvironmentAccessPolicy environmentAccessPolicy,
    ILogger<KanbanAuthService> logger,
    IHttpContextAccessor? httpContextAccessor = null)
{
    private const string InternalProfileProvider = "kanban";
    private const string LegacyMicrosoftProvider = "MicrosoftEntra";

    public async Task<AuthSessionDto> SignInAsync(
        VerifiedProviderIdentity identity,
        string clientKind,
        string deviceName,
        CancellationToken cancellationToken = default)
    {
        var resolved = await ResolveIdentityContextAsync(identity, clientKind, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, resolved.User.Id, cancellationToken);
        var session = await CreateSessionAsync(
            db,
            resolved.User.Id,
            resolved.UserIdentityId,
            clientKind,
            deviceName,
            cancellationToken,
            signInPlatform: ReportedPlatform(clientKind));
        await transaction.CommitAsync(cancellationToken);
        return session;
    }

    public async Task<AuthUserDto> ResolveIdentityAsync(
        VerifiedProviderIdentity identity,
        string clientKind,
        CancellationToken cancellationToken = default) =>
        (await ResolveIdentityContextAsync(identity, clientKind, cancellationToken)).User;

    public async Task<ResolvedIdentityContext> ResolveIdentityContextAsync(
        VerifiedProviderIdentity identity,
        string clientKind,
        CancellationToken cancellationToken = default,
        bool? isMcpLogin = null)
    {
        await environmentAccessPolicy.EnsureIdentityAllowedAsync(identity, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var userIdentity = await FindUserIdentityAsync(db, identity, cancellationToken);

        UserProfileEntity user;
        var accountCreated = false;
        if (userIdentity?.UserProfile != null)
        {
            return await ResolveExistingIdentityAsync(db, identity, userIdentity.UserProfileId, cancellationToken);
        }
        else
        {
            await EnsureGoogleEmailDoesNotRequireExplicitLinkAsync(db, identity, cancellationToken);
            user = await FindLegacyMicrosoftUserAsync(db, identity, cancellationToken) ??
                   new UserProfileEntity
                   {
                       Provider = InternalProfileProvider,
                       SubjectId = CreateInternalProfileSubject(),
                       SignupPlatform = ReportedPlatform(clientKind, isMcpLogin)
                   };

            if (user.Id == 0)
            {
                db.UserProfiles.Add(user);
                accountCreated = true;
            }
        }

        try
        {
            await using var transaction = user.Id == 0
                ? await db.Database.BeginTransactionAsync(cancellationToken)
                : await ProfileMutationLock.BeginAsync(db, user.Id, cancellationToken);
            if (user.Id != 0)
            {
                await db.Entry(user).ReloadAsync(cancellationToken);
                await ProfileMutationLock.RequireActiveActorAsync(db, user.Id, cancellationToken);
            }
            UpdateProfile(user, identity);
            SeedBillingContactIfMissing(user, identity);
            userIdentity = CreateIdentity(user, identity);
            db.UserIdentities.Add(userIdentity);
            await db.SaveChangesAsync(cancellationToken);
            if (accountCreated)
            {
                await transactionalEmailOutbox.AddOnceAsync(db,
                    new TransactionalEmailRequest(
                        TransactionalEmailTemplate.AccountCreated,
                        identity.Email,
                        identity.DisplayName,
                        user.Id,
                        $"account_created:{user.Id}"),
                    cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueIdentityConstraint(exception))
        {
            db.ChangeTracker.Clear();
            userIdentity = await FindUserIdentityAsync(db, identity, cancellationToken) ??
                           throw new InvalidOperationException("Sign-in identity already existed but could not be loaded.");
            return await ResolveExistingIdentityAsync(db, identity, userIdentity.UserProfileId, cancellationToken);
        }

        if (accountCreated)
        {
            logger.LogInformation(
                "Kanban account created. Provider={Provider}; ClientKind={ClientKind}",
                identity.Provider,
                clientKind);
            abuseEventLogger.Record(null, "account_created", "created", provider: identity.Provider, clientKind: clientKind);
        }

        return new ResolvedIdentityContext(ToUserDto(user, userIdentity!.Id), userIdentity.Id);
    }

    public async Task<AuthSessionDto> RefreshSessionAsync(
        string refreshToken,
        string clientKind,
        string deviceName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            throw new UnauthorizedAccessException("Refresh token is required.");
        }

        var refreshHash = HashSecret(refreshToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var session = await db.UserSessions
            .AsNoTracking()
            .Include(item => item.UserProfile)
            .SingleOrDefaultAsync(item => item.RefreshTokenHash == refreshHash, cancellationToken);
        if (session?.UserProfile == null || session.RevokedAt != null || session.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            throw new UnauthorizedAccessException("Session expired.");
        }

        await environmentAccessPolicy.EnsureProfileAllowedAsync(session.UserProfileId, cancellationToken);
        if (session.ClientKind.Equals(BrowserSessionOptions.ClientKind, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Browser cookie sessions cannot be refreshed through the native token endpoint.");
        }

        await using var transaction = await ProfileMutationLock.BeginAsync(db, session.UserProfileId, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var consumed = await db.UserSessions
            .Where(item => item.Id == session.Id &&
                           item.RefreshTokenHash == refreshHash &&
                           item.RevokedAt == null &&
                           item.ExpiresAt == session.ExpiresAt)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.RevokedAt, now)
                .SetProperty(item => item.LastUsedAt, now), cancellationToken);

        if (consumed != 1 || session.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            throw new UnauthorizedAccessException("Session expired.");
        }

        var replacement = await CreateSessionAsync(
            db,
            session.UserProfileId,
            session.UserIdentityId,
            clientKind,
            deviceName,
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return replacement;
    }

    public async Task LogoutAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return;
        }

        var refreshHash = HashSecret(refreshToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var session = await db.UserSessions.SingleOrDefaultAsync(item => item.RefreshTokenHash == refreshHash, cancellationToken);
        if (session != null && session.RevokedAt == null)
        {
            session.RevokedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<AuthUserDto> GetUserAsync(
        int userProfileId,
        CancellationToken cancellationToken = default,
        string? sessionKey = null)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var user = await db.UserProfiles
            .AsNoTracking()
            .Include(item => item.Identities)
            .SingleAsync(item => item.Id == userProfileId, cancellationToken);
        int? currentIdentityId = null;
        if (!string.IsNullOrWhiteSpace(sessionKey))
        {
            currentIdentityId = await db.UserSessions
                .Where(item => item.UserProfileId == userProfileId && item.SessionKey == sessionKey && item.RevokedAt == null)
                .Select(item => item.UserIdentityId)
                .SingleOrDefaultAsync(cancellationToken);
        }

        return ToUserDto(user, currentIdentityId);
    }

    public async Task<IdentityLinkResponseDto> LinkIdentityAsync(
        int userProfileId,
        VerifiedProviderIdentity identity,
        CancellationToken cancellationToken = default,
        string clientKind = "",
        string deviceName = "",
        string? sessionKey = null)
    {
        await environmentAccessPolicy.EnsureProfileAllowedAsync(userProfileId, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, userProfileId, cancellationToken);
        await ProfileMutationLock.RequireActiveActorAsync(db, userProfileId, cancellationToken);
        var requestContext = accountSecurityRequestContextAccessor.Capture(clientKind, deviceName);
        var existingIdentity = await db.UserIdentities.SingleOrDefaultAsync(
            item => item.Provider == identity.Provider &&
                    item.Issuer == identity.Issuer &&
                    item.Subject == identity.Subject,
            cancellationToken);
        if (existingIdentity != null && existingIdentity.UserProfileId != userProfileId)
        {
            await RecordBlockedSecurityEventAsync(
                db,
                userProfileId,
                AccountSecurityEventNames.SignInMethodLinkConflict,
                AccountSecurityEventNames.ResultConflict,
                identity.Provider,
                identity.Email,
                identity.EmailVerified,
                null,
                DateTimeOffset.UtcNow,
                requestContext,
                new Dictionary<string, string?>
                {
                    ["reason"] = "provider_identity_already_linked"
                },
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            throw new IdentityLinkConflictException();
        }

        var user = await db.UserProfiles.SingleAsync(item => item.Id == userProfileId, cancellationToken);
        var noticeRecipientEmail = user.Email;
        var noticeRecipientDisplayName = user.DisplayName;
        var linkedAt = DateTimeOffset.UtcNow;
        UserIdentityEntity? linkedIdentity = null;
        var result = "linked";
        if (existingIdentity != null)
        {
            UpdateIdentity(existingIdentity, identity);
            result = "already_linked";
            UpdateProfile(user, identity);
            SeedBillingContactIfMissing(user, identity);
            await db.SaveChangesAsync(cancellationToken);
        }
        else
        {
            linkedIdentity = new UserIdentityEntity
            {
                UserProfileId = userProfileId,
                Provider = identity.Provider,
                Issuer = identity.Issuer,
                Subject = identity.Subject,
                TenantId = identity.TenantId,
                Email = identity.Email,
                EmailVerified = identity.EmailVerified,
                DisplayName = identity.DisplayName,
                CreatedAt = linkedAt,
                LastUsedAt = linkedAt
            };
            db.UserIdentities.Add(linkedIdentity);
            UpdateProfile(user, identity);
            SeedBillingContactIfMissing(user, identity);
            await db.SaveChangesAsync(cancellationToken);
            accountSecurityAuditWriter.Add(db, CreateSecurityEvent(
                userProfileId,
                AccountSecurityEventNames.SignInMethodLinked,
                AccountSecurityEventNames.ResultSuccess,
                identity.Provider,
                identity.Email,
                identity.EmailVerified,
                linkedIdentity.Id,
                linkedAt,
                requestContext,
                $"sign_in_method_linked:{linkedIdentity.Id}",
                new Dictionary<string, string?>
                {
                    ["providerName"] = FormatProviderName(identity.Provider)
                }));
            await db.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        if (linkedIdentity is not null)
        {
            await transactionalEmailOutbox.EnqueueOnceAsync(
                new TransactionalEmailRequest(
                    TransactionalEmailTemplate.SignInMethodLinked,
                    noticeRecipientEmail,
                    noticeRecipientDisplayName,
                    userProfileId,
                    $"sign_in_method_linked:{linkedIdentity.Id}",
                    new Dictionary<string, string?>
                    {
                        ["providerName"] = FormatProviderName(identity.Provider),
                        ["linkedEmail"] = identity.EmailVerified ? identity.Email : null,
                        ["linkedAt"] = FormatUtcDateTime(linkedAt)
                    }),
                cancellationToken);
        }

        return new IdentityLinkResponseDto
        {
            User = await GetUserAsync(userProfileId, cancellationToken, sessionKey),
            Result = result
        };
    }

    public async Task<BillingContactCandidate> PrepareBillingContactUpdateAsync(
        int userProfileId,
        string email,
        CancellationToken cancellationToken = default)
    {
        var normalizedEmail = NormalizeEmail(email);
        if (string.IsNullOrWhiteSpace(normalizedEmail))
        {
            throw new InvalidOperationException("Choose a verified linked sign-in email for billing.");
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, userProfileId, cancellationToken);
        await ProfileMutationLock.RequireActiveActorAsync(db, userProfileId, cancellationToken);
        var identities = await db.UserIdentities
            .AsNoTracking()
            .Where(item => item.UserProfileId == userProfileId && item.EmailVerified)
            .ToListAsync(cancellationToken);

        var identity = identities
            .OrderBy(item => item.CreatedAt)
            .FirstOrDefault(item =>
                string.Equals(item.Email.Trim(), email.Trim(), StringComparison.OrdinalIgnoreCase));
        if (identity == null)
        {
            throw new InvalidOperationException("Billing email must be one of your verified linked sign-in emails.");
        }

        return new BillingContactCandidate(
            identity.Email.Trim(),
            ResolveDisplayName(identity.DisplayName, identity.Email));
    }

    public async Task<AuthUserDto> SetBillingContactAsync(
        int userProfileId,
        BillingContactCandidate contact,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, userProfileId, cancellationToken);
        await ProfileMutationLock.RequireActiveActorAsync(db, userProfileId, cancellationToken);
        var user = await db.UserProfiles
            .Include(item => item.Identities)
            .SingleAsync(item => item.Id == userProfileId, cancellationToken);
        user.BillingEmail = contact.Email;
        user.BillingDisplayName = contact.DisplayName;
        user.BillingEmailUpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ToUserDto(user);
    }

    public async Task<BillingContactCandidate> GetBillingContactAsync(
        int userProfileId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var user = await db.UserProfiles
            .AsNoTracking()
            .SingleAsync(item => item.Id == userProfileId, cancellationToken);

        var email = string.IsNullOrWhiteSpace(user.BillingEmail) ? user.Email : user.BillingEmail;
        var displayName = string.IsNullOrWhiteSpace(user.BillingDisplayName) ? user.DisplayName : user.BillingDisplayName;
        return new BillingContactCandidate(email ?? string.Empty, displayName ?? string.Empty);
    }

    public Task<AuthUserDto> UnlinkIdentityAsync(
        int userProfileId,
        int identityId,
        CancellationToken cancellationToken = default,
        string clientKind = "",
        string deviceName = "") =>
        throw new IdentityReauthorizationException(
            "identity_reauthentication_required",
            "Verify with another linked sign-in method before removing this one.");

    public async Task<AuthSessionDto> UnlinkIdentityAsync(
        int userProfileId,
        int identityId,
        string sessionKey,
        string reauthorizationGrant,
        CancellationToken cancellationToken = default,
        string clientKind = "",
        string deviceName = "")
    {
        if (string.IsNullOrWhiteSpace(reauthorizationGrant))
        {
            throw new IdentityReauthorizationException(
                "identity_reauthentication_required",
                "Verify with another linked sign-in method before removing this one.");
        }

        await environmentAccessPolicy.EnsureProfileAllowedAsync(userProfileId, cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, userProfileId, cancellationToken);
        await ProfileMutationLock.RequireActiveActorAsync(db, userProfileId, cancellationToken);
        var requestContext = accountSecurityRequestContextAccessor.Capture(clientKind, deviceName);
        var now = DateTimeOffset.UtcNow;
        var initiatingSession = await db.UserSessions.SingleOrDefaultAsync(
            item => item.UserProfileId == userProfileId && item.SessionKey == sessionKey,
            cancellationToken);
        if (initiatingSession == null || initiatingSession.RevokedAt != null || initiatingSession.ExpiresAt <= now)
        {
            throw new IdentityReauthorizationException(
                "identity_reauthentication_invalid",
                "The current session is no longer active.");
        }

        var identities = await db.UserIdentities
            .Where(item => item.UserProfileId == userProfileId)
            .OrderBy(item => item.Id)
            .ToListAsync(cancellationToken);
        var target = identities.SingleOrDefault(item => item.Id == identityId);
        if (target == null)
        {
            throw new KeyNotFoundException("Sign-in method was not found.");
        }

        if (identities.Count <= 1)
        {
            await RecordBlockedSecurityEventAsync(
                db,
                userProfileId,
                AccountSecurityEventNames.SignInMethodUnlinkLastBlocked,
                AccountSecurityEventNames.ResultBlocked,
                target.Provider,
                target.Email,
                target.EmailVerified,
                target.Id,
                now,
                requestContext,
                new Dictionary<string, string?> { ["reason"] = "last_sign_in_method" },
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            throw new IdentityReauthorizationException(
                "last_identity",
                "Add another sign-in method before removing this one.");
        }

        var handleHash = HashSecret(reauthorizationGrant);
        var grant = await db.IdentityReauthorizationGrants.SingleOrDefaultAsync(
            item => item.HandleHash == handleHash,
            cancellationToken);
        var expired = grant != null && grant.ExpiresAt <= now;
        if (grant == null ||
            grant.ConsumedAt != null ||
            expired ||
            grant.UserProfileId != userProfileId ||
            grant.InitiatingUserSessionId != initiatingSession.Id ||
            grant.TargetUserIdentityId != target.Id)
        {
            throw new IdentityReauthorizationException(
                expired ? "identity_reauthentication_expired" : "identity_reauthentication_invalid",
                expired
                    ? "Identity verification expired. Verify again before removing this sign-in method."
                    : "Identity verification could not be accepted.");
        }

        var verifiedIdentity = identities.SingleOrDefault(item => item.Id == grant.VerifiedUserIdentityId);
        if (verifiedIdentity == null || verifiedIdentity.Id == target.Id)
        {
            throw new IdentityReauthorizationException(
                "identity_reauthentication_wrong_identity",
                "Verify with a different linked sign-in method before removing this one.");
        }

        var user = await db.UserProfiles.SingleAsync(item => item.Id == userProfileId, cancellationToken);
        var noticeRecipientEmail = user.Email;
        var noticeRecipientDisplayName = user.DisplayName;
        var removedProviderName = FormatProviderName(target.Provider);
        var removedEmail = target.EmailVerified ? target.Email : null;
        if (IsLegacyProfileIdentity(user, target))
        {
            AssignInternalProfileIdentity(user);
        }

        accountSecurityAuditWriter.Add(db, CreateSecurityEvent(
            userProfileId,
            AccountSecurityEventNames.SignInMethodUnlinked,
            AccountSecurityEventNames.ResultSuccess,
            target.Provider,
            target.Email,
            target.EmailVerified,
            target.Id,
            now,
            requestContext,
            $"sign_in_method_unlinked:{identityId}",
            new Dictionary<string, string?>
            {
                ["providerName"] = removedProviderName,
                ["verifiedIdentityId"] = verifiedIdentity.Id.ToString(CultureInfo.InvariantCulture)
            }));

        var sessionsToRevoke = await db.UserSessions
            .Where(item => item.UserProfileId == userProfileId &&
                           item.RevokedAt == null &&
                           (item.Id == initiatingSession.Id ||
                            item.UserIdentityId == target.Id ||
                            item.UserIdentityId == null))
            .ToListAsync(cancellationToken);
        foreach (var session in sessionsToRevoke)
        {
            session.RevokedAt = now;
            session.LastUsedAt = now;
        }

        var loginCodeCandidates = await db.AuthLoginCodes
            .Where(item => item.UserProfileId == userProfileId &&
                           item.ConsumedAt == null)
            .ToListAsync(cancellationToken);
        var loginCodesToInvalidate = loginCodeCandidates.Where(item =>
            item.ExpiresAt > now &&
            (item.UserIdentityId == target.Id || item.UserIdentityId == null));
        foreach (var loginCode in loginCodesToInvalidate)
        {
            loginCode.ConsumedAt = now;
        }

        RefreshProfileFromRemainingIdentities(user, identities.Where(item => item.Id != target.Id));
        db.UserIdentities.Remove(target);
        grant.ConsumedAt = now;
        await db.SaveChangesAsync(cancellationToken);

        var replacementSession = await CreateSessionAsync(
            db,
            userProfileId,
            verifiedIdentity.Id,
            string.IsNullOrWhiteSpace(initiatingSession.ClientKind) ? clientKind : initiatingSession.ClientKind,
            string.IsNullOrWhiteSpace(initiatingSession.DeviceName) ? deviceName : initiatingSession.DeviceName,
            cancellationToken,
            enforceEnvironmentAccess: false);
        await transaction.CommitAsync(cancellationToken);

        await transactionalEmailOutbox.EnqueueOnceAsync(
            new TransactionalEmailRequest(
                TransactionalEmailTemplate.SignInMethodUnlinked,
                noticeRecipientEmail,
                noticeRecipientDisplayName,
                userProfileId,
                $"sign_in_method_unlinked:{identityId}",
                new Dictionary<string, string?>
                {
                    ["providerName"] = removedProviderName,
                    ["removedEmail"] = removedEmail,
                    ["removedAt"] = FormatUtcDateTime(now)
                }),
            cancellationToken);

        return replacementSession;
    }

    public async Task<string> GetSessionKeyAsync(int sessionId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var session = await db.UserSessions.AsNoTracking().SingleOrDefaultAsync(
            item => item.Id == sessionId && item.RevokedAt == null,
            cancellationToken);
        if (session == null || session.ExpiresAt <= now)
        {
            throw new UnauthorizedAccessException("The current Kanban session is no longer active.");
        }

        return session.SessionKey;
    }

    private async Task RecordBlockedSecurityEventAsync(
        KanbanDbContext db,
        int userProfileId,
        string eventType,
        string result,
        string provider,
        string providerEmail,
        bool providerEmailVerified,
        int? userIdentityId,
        DateTimeOffset occurredAt,
        AccountSecurityRequestContext requestContext,
        IReadOnlyDictionary<string, string?> metadata,
        CancellationToken cancellationToken)
    {
        try
        {
            accountSecurityAuditWriter.Add(db, CreateSecurityEvent(
                userProfileId,
                eventType,
                result,
                provider,
                providerEmail,
                providerEmailVerified,
                userIdentityId,
                occurredAt,
                requestContext,
                $"{eventType}:{userProfileId}:{occurredAt.UtcTicks}",
                metadata));
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Failed to record blocked account security event. EventType={EventType}; Result={Result}; Provider={Provider}; ErrorType={ErrorType}",
                eventType,
                result,
                provider,
                ex.GetType().FullName);
        }
    }

    private static AccountSecurityAuditEvent CreateSecurityEvent(
        int userProfileId,
        string eventType,
        string result,
        string provider,
        string providerEmail,
        bool providerEmailVerified,
        int? userIdentityId,
        DateTimeOffset occurredAt,
        AccountSecurityRequestContext requestContext,
        string correlationId,
        IReadOnlyDictionary<string, string?> metadata)
    {
        return new AccountSecurityAuditEvent(
            userProfileId,
            eventType,
            result,
            provider,
            providerEmail,
            providerEmailVerified,
            userIdentityId,
            occurredAt,
            requestContext,
            correlationId,
            metadata);
    }

    public async Task<string> CreateLoginCodeAsync(
        int userProfileId,
        string clientKind,
        string deviceName,
        CancellationToken cancellationToken = default,
        int? userIdentityId = null,
        bool isMcpLogin = false)
    {
        await environmentAccessPolicy.EnsureProfileAllowedAsync(userProfileId, cancellationToken);
        var code = CreateRandomToken();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, userProfileId, cancellationToken);
        await RequireSessionIdentityAsync(db, userProfileId, userIdentityId, cancellationToken);
        db.AuthLoginCodes.Add(new AuthLoginCodeEntity
        {
            UserProfileId = userProfileId,
            UserIdentityId = userIdentityId,
            CodeHash = HashSecret(code),
            ClientKind = NormalizeClientKind(clientKind),
            IsMcpLogin = clientKind == AuthClientKinds.Web && isMcpLogin ? true : null,
            DeviceName = NormalizeDeviceName(deviceName),
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5)
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return code;
    }

    public async Task<AuthSessionDto> ExchangeLoginCodeAsync(
        string code,
        string clientKind,
        string deviceName,
        CancellationToken cancellationToken = default)
    {
        var codeHash = HashSecret(code);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var loginCode = await db.AuthLoginCodes
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.CodeHash == codeHash, cancellationToken);
        if (loginCode == null || loginCode.ConsumedAt != null || loginCode.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            throw new UnauthorizedAccessException("Login code expired.");
        }

        await environmentAccessPolicy.EnsureProfileAllowedAsync(loginCode.UserProfileId, cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, loginCode.UserProfileId, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var consumed = await db.AuthLoginCodes
            .Where(item => item.Id == loginCode.Id &&
                           item.CodeHash == codeHash &&
                           item.ConsumedAt == null &&
                           item.ExpiresAt == loginCode.ExpiresAt)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ConsumedAt, now), cancellationToken);

        if (consumed != 1 || loginCode.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            throw new UnauthorizedAccessException("Login code expired.");
        }

        var replacement = await CreateSessionAsync(
            db,
            loginCode.UserProfileId,
            loginCode.UserIdentityId,
            string.IsNullOrWhiteSpace(clientKind) ? loginCode.ClientKind : clientKind,
            string.IsNullOrWhiteSpace(deviceName) ? loginCode.DeviceName : deviceName,
            cancellationToken,
            signInPlatform: ReportedPlatform(loginCode.ClientKind, loginCode.IsMcpLogin == true));

        await transaction.CommitAsync(cancellationToken);
        return replacement;
    }

    private async Task<AuthSessionDto> CreateSessionAsync(
        KanbanDbContext db,
        int userProfileId,
        int? userIdentityId,
        string clientKind,
        string deviceName,
        CancellationToken cancellationToken,
        bool enforceEnvironmentAccess = true,
        string? signInPlatform = null)
    {
        if (enforceEnvironmentAccess)
        {
            await environmentAccessPolicy.EnsureProfileAllowedAsync(userProfileId, cancellationToken);
        }
        var user = await db.UserProfiles
            .Include(item => item.Identities)
            .SingleAsync(item => item.Id == userProfileId, cancellationToken);
        await RequireSessionIdentityAsync(db, userProfileId, userIdentityId, cancellationToken);
        if (user.DeletionRequestedAt is null)
        {
            RefreshProfileFromRemainingIdentities(user, user.Identities);
            if (signInPlatform is not null)
            {
                user.LastSignInPlatform = signInPlatform;
                user.LastActivePlatform = SessionPlatform(signInPlatform);
            }
        }

        var now = DateTimeOffset.UtcNow;
        var options = tokenOptions.Value;
        var sessionKey = CreateRandomToken(32);
        var refreshToken = CreateRandomToken();
        var refreshExpiresAt = now.AddDays(Math.Clamp(options.RefreshTokenDays, 1, 180));
        db.UserSessions.Add(new UserSessionEntity
        {
            UserProfileId = user.Id,
            UserIdentityId = userIdentityId,
            SessionKey = sessionKey,
            RefreshTokenHash = HashSecret(refreshToken),
            ClientKind = NormalizeClientKind(clientKind),
            DeviceName = NormalizeDeviceName(deviceName),
            CreatedAt = now,
            LastUsedAt = now,
            ExpiresAt = refreshExpiresAt
        });
        await db.SaveChangesAsync(cancellationToken);

        var accessExpiresAt = now.AddMinutes(Math.Clamp(options.AccessTokenMinutes, 1, 120));
        return new AuthSessionDto
        {
            SessionKey = sessionKey,
            AccessToken = CreateAccessToken(user, sessionKey, accessExpiresAt, signInPlatform ?? ReportedPlatform(clientKind)),
            AccessTokenExpiresAt = accessExpiresAt,
            RefreshToken = refreshToken,
            RefreshTokenExpiresAt = refreshExpiresAt,
            User = ToUserDto(user, userIdentityId)
        };
    }

    private string CreateAccessToken(UserProfileEntity user, string sessionKey, DateTimeOffset expiresAt, string? platform)
    {
        var options = tokenOptions.Value;
        var signingKey = options.SigningKey;
        if (string.IsNullOrWhiteSpace(signingKey))
        {
            throw new InvalidOperationException("Authentication:KanbanTokens:SigningKey is required.");
        }

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new("kt_uid", user.Id.ToString()),
            new("sid", sessionKey),
            new("name", user.DisplayName),
            new("email", user.Email)
        };
        if (platform is not null)
            claims.Add(new Claim(Identity.ActivityPlatformAccessor.PlatformClaim, SessionPlatform(platform)));
        var token = new JwtSecurityToken(
            issuer: options.Issuer,
            audience: options.Audience,
            claims: claims,
            notBefore: DateTime.UtcNow,
            expires: expiresAt.UtcDateTime,
            signingCredentials: credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static async Task<UserProfileEntity?> FindLegacyMicrosoftUserAsync(
        KanbanDbContext db,
        VerifiedProviderIdentity identity,
        CancellationToken cancellationToken)
    {
        if (!identity.Provider.Equals("microsoft", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return await db.UserProfiles.SingleOrDefaultAsync(
            user => user.Provider == LegacyMicrosoftProvider &&
                    user.SubjectId == identity.Subject &&
                    !user.Identities.Any(),
            cancellationToken);
    }

    private static async Task EnsureGoogleEmailDoesNotRequireExplicitLinkAsync(
        KanbanDbContext db,
        VerifiedProviderIdentity identity,
        CancellationToken cancellationToken)
    {
        if (!identity.Provider.Equals(GoogleSignInService.Provider, StringComparison.OrdinalIgnoreCase) ||
            !identity.EmailVerified ||
            string.IsNullOrWhiteSpace(identity.Email))
        {
            return;
        }

        var normalizedEmail = NormalizeEmail(identity.Email);
        var collisionExists = await db.UserIdentities.AsNoTracking().AnyAsync(
            item => item.EmailVerified && item.Email.ToLower() == normalizedEmail,
            cancellationToken);
        if (collisionExists)
        {
            throw new AccountLinkRequiredException();
        }
    }

    private static Task<UserIdentityEntity?> FindUserIdentityAsync(
        KanbanDbContext db,
        VerifiedProviderIdentity identity,
        CancellationToken cancellationToken) =>
        db.UserIdentities
            .Include(item => item.UserProfile)
            .SingleOrDefaultAsync(
                item => item.Provider == identity.Provider &&
                        item.Issuer == identity.Issuer &&
                        item.Subject == identity.Subject,
                cancellationToken);

    private static UserIdentityEntity CreateIdentity(UserProfileEntity user, VerifiedProviderIdentity identity)
    {
        var now = DateTimeOffset.UtcNow;
        return new UserIdentityEntity
        {
            UserProfile = user,
            Provider = identity.Provider,
            Issuer = identity.Issuer,
            Subject = identity.Subject,
            TenantId = identity.TenantId,
            Email = identity.Email,
            EmailVerified = identity.EmailVerified,
            DisplayName = identity.DisplayName,
            CreatedAt = now,
            LastUsedAt = now
        };
    }

    private static bool IsUniqueIdentityConstraint(DbUpdateException exception)
    {
        var message = exception.InnerException?.Message ?? exception.Message;
        return message.Contains("IX_UserIdentities_Provider_Issuer_Subject", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("UNIQUE constraint failed: UserIdentities.Provider, UserIdentities.Issuer, UserIdentities.Subject", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLegacyProfileIdentity(UserProfileEntity user, UserIdentityEntity identity) =>
        user.Provider.Equals(identity.Provider, StringComparison.OrdinalIgnoreCase) &&
        user.SubjectId.Equals(identity.Subject, StringComparison.Ordinal);

    private static void AssignInternalProfileIdentity(UserProfileEntity user)
    {
        user.Provider = InternalProfileProvider;
        user.SubjectId = user.Id > 0 ? $"profile:{user.Id}" : CreateInternalProfileSubject();
    }

    private static string CreateInternalProfileSubject() => $"profile:{Guid.NewGuid():N}";

    private static void UpdateProfile(UserProfileEntity user, VerifiedProviderIdentity identity)
    {
        user.DisplayName = ResolveDisplayName(identity.DisplayName, identity.Email, user.DisplayName);
        user.Email = identity.Email;
        user.LastSeenAt = DateTimeOffset.UtcNow;
    }

    private static void RefreshProfileFromRemainingIdentities(
        UserProfileEntity user,
        IEnumerable<UserIdentityEntity> remainingIdentities)
    {
        var identity = remainingIdentities
            .OrderByDescending(HasHumanDisplayName)
            .ThenByDescending(item => item.EmailVerified)
            .ThenByDescending(item => item.LastUsedAt)
            .ThenByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.Id)
            .FirstOrDefault();

        if (identity == null)
        {
            return;
        }

        user.DisplayName = ResolveDisplayName(identity.DisplayName, identity.Email);
        user.Email = identity.Email;
        user.LastSeenAt = DateTimeOffset.UtcNow;
    }

    private static void SeedBillingContactIfMissing(UserProfileEntity user, VerifiedProviderIdentity identity)
    {
        if (!identity.EmailVerified ||
            string.IsNullOrWhiteSpace(identity.Email) ||
            !string.IsNullOrWhiteSpace(user.BillingEmail))
        {
            return;
        }

        user.BillingEmail = identity.Email.Trim();
        user.BillingDisplayName = ResolveDisplayName(identity.DisplayName, identity.Email, user.DisplayName);
        user.BillingEmailUpdatedAt = DateTimeOffset.UtcNow;
    }

    private static void UpdateIdentity(UserIdentityEntity userIdentity, VerifiedProviderIdentity identity)
    {
        userIdentity.Email = identity.Email;
        userIdentity.EmailVerified = identity.EmailVerified;
        userIdentity.DisplayName = ResolveDisplayName(identity.DisplayName, identity.Email, userIdentity.DisplayName);
        userIdentity.TenantId = identity.TenantId;
        userIdentity.LastUsedAt = DateTimeOffset.UtcNow;
    }

    private static string FormatProviderName(string provider) =>
        provider.Trim().ToLowerInvariant() switch
        {
            "apple" => "Apple",
            "microsoft" => "Microsoft",
            "microsoftentra" => "Microsoft",
            "google" => "Google",
            _ => string.IsNullOrWhiteSpace(provider) ? "Sign-in provider" : provider.Trim()
        };

    private static string FormatUtcDateTime(DateTimeOffset value) =>
        value.UtcDateTime.ToString("MMM d, yyyy 'at' h:mm tt 'UTC'", CultureInfo.InvariantCulture);

    private static AuthUserDto ToUserDto(UserProfileEntity user, int? currentIdentityId = null) => new()
    {
        Id = user.Id,
        DisplayName = user.DisplayName,
        Email = user.Email,
        BillingEmail = string.IsNullOrWhiteSpace(user.BillingEmail) ? user.Email : user.BillingEmail,
        BillingDisplayName = string.IsNullOrWhiteSpace(user.BillingDisplayName) ? user.DisplayName : user.BillingDisplayName,
        BillingEmailUpdatedAt = user.BillingEmailUpdatedAt,
        CurrentIdentityId = currentIdentityId,
        Identities = user.Identities
            .OrderBy(identity => identity.Provider)
            .ThenBy(identity => identity.CreatedAt)
            .Select(identity => new UserIdentityDto
            {
                Id = identity.Id,
                Provider = identity.Provider,
                Issuer = identity.Issuer,
                Subject = identity.Subject,
                TenantId = identity.TenantId,
                Email = identity.Email,
                EmailVerified = identity.EmailVerified,
                DisplayName = identity.DisplayName,
                CreatedAt = identity.CreatedAt,
                LastUsedAt = identity.LastUsedAt
            })
            .ToList()
    };

    public static string HashSecret(string secret)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(bytes);
    }

    private static string CreateRandomToken(int byteCount = 48)
    {
        Span<byte> bytes = stackalloc byte[byteCount];
        RandomNumberGenerator.Fill(bytes);
        return Base64UrlEncoder.Encode(bytes.ToArray());
    }

    private static string NormalizeClientKind(string clientKind) =>
        string.IsNullOrWhiteSpace(clientKind) ? "unknown" : clientKind.Trim()[..Math.Min(clientKind.Trim().Length, 40)];

    private static string NormalizeDeviceName(string deviceName) =>
        string.IsNullOrWhiteSpace(deviceName) ? "Unknown device" : deviceName.Trim()[..Math.Min(deviceName.Trim().Length, 160)];

    private static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    private static string ResolveDisplayName(string? displayName, string? email, string? currentDisplayName = null)
    {
        if (HasHumanDisplayName(displayName))
        {
            return displayName!.Trim();
        }

        if (HasHumanDisplayName(currentDisplayName))
        {
            return currentDisplayName!.Trim();
        }

        return string.IsNullOrWhiteSpace(email) ? "You" : email.Trim();
    }

    private static bool HasHumanDisplayName(UserIdentityEntity identity) =>
        HasHumanDisplayName(identity.DisplayName);

    private static bool HasHumanDisplayName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        return !LooksLikeEmail(trimmed);
    }

    private static bool LooksLikeEmail(string value)
    {
        var at = value.IndexOf('@');
        return at > 0 && at < value.Length - 1;
    }

    private static string Trim(string value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        return trimmed[..Math.Min(trimmed.Length, maxLength)];
    }
}

public sealed record ResolvedIdentityContext(AuthUserDto User, int UserIdentityId);

public sealed record BillingContactCandidate(string Email, string DisplayName);
