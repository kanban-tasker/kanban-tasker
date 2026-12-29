using System.Net.Mail;
using System.Security.Claims;
using KanbanTasker.DataAccess;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Auth;

public sealed class EnvironmentAccessOptions
{
    public const string SectionName = "Authentication:EnvironmentAccess";
    public const string UnrestrictedMode = "Unrestricted";
    public const string EmailAllowlistMode = "EmailAllowlist";

    public string Mode { get; set; } = UnrestrictedMode;
    public string[] AllowedEmails { get; set; } = [];
}

public sealed class EnvironmentAccessDeniedException : UnauthorizedAccessException
{
    public const string Code = "environment_access_denied";
    public const string SafeMessage = "This environment is restricted to approved testers.";

    public EnvironmentAccessDeniedException()
        : base(SafeMessage)
    {
    }
}

public sealed class EnvironmentAccessPolicy(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IOptions<EnvironmentAccessOptions> options)
{
    private readonly HashSet<string> _allowedEmails = NormalizeAllowedEmails(options.Value.AllowedEmails);
    private readonly bool _isRestricted = options.Value.Mode.Equals(
        EnvironmentAccessOptions.EmailAllowlistMode,
        StringComparison.OrdinalIgnoreCase);

    public bool IsRestricted => _isRestricted;

    public async Task EnsureIdentityAllowedAsync(
        VerifiedProviderIdentity identity,
        CancellationToken cancellationToken = default)
    {
        if (!_isRestricted || IsAllowedVerifiedEmail(identity.Email, identity.EmailVerified))
        {
            return;
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var userProfileId = await db.UserIdentities
            .AsNoTracking()
            .Where(item =>
                item.Provider == identity.Provider &&
                item.Issuer == identity.Issuer &&
                item.Subject == identity.Subject)
            .Select(item => (int?)item.UserProfileId)
            .SingleOrDefaultAsync(cancellationToken);

        if (userProfileId.HasValue &&
            await IsProfileAllowedAsync(db, userProfileId.Value, cancellationToken))
        {
            return;
        }

        throw new EnvironmentAccessDeniedException();
    }

    public async Task EnsureProfileAllowedAsync(
        int userProfileId,
        CancellationToken cancellationToken = default)
    {
        if (!_isRestricted)
        {
            return;
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        if (!await IsProfileAllowedAsync(db, userProfileId, cancellationToken))
        {
            throw new EnvironmentAccessDeniedException();
        }
    }

    public async Task<bool> IsPrincipalAllowedAsync(
        ClaimsPrincipal principal,
        CancellationToken cancellationToken = default)
    {
        if (!_isRestricted ||
            principal.Identity?.AuthenticationType == LocalDevelopmentAuthenticationHandler.SchemeName)
        {
            return true;
        }

        var profileIdValue = principal.FindFirstValue("kt_uid");
        if (int.TryParse(profileIdValue, out var userProfileId))
        {
            try
            {
                await EnsureProfileAllowedAsync(userProfileId, cancellationToken);
                return true;
            }
            catch (EnvironmentAccessDeniedException)
            {
                return false;
            }
        }

        VerifiedProviderIdentity identity;
        try
        {
            identity = MicrosoftIdentityReader.Read(principal);
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var linkedProfileId = await db.UserIdentities
            .AsNoTracking()
            .Where(item =>
                item.Provider == identity.Provider &&
                item.Issuer == identity.Issuer &&
                item.Subject == identity.Subject)
            .Select(item => (int?)item.UserProfileId)
            .SingleOrDefaultAsync(cancellationToken);
        return linkedProfileId.HasValue &&
               await IsProfileAllowedAsync(db, linkedProfileId.Value, cancellationToken);
    }

    public static string NormalizeEmail(string email)
    {
        var trimmed = email.Trim();
        try
        {
            return new MailAddress(trimmed).Address.ToLowerInvariant();
        }
        catch (FormatException)
        {
            return string.Empty;
        }
    }

    private async Task<bool> IsProfileAllowedAsync(
        KanbanDbContext db,
        int userProfileId,
        CancellationToken cancellationToken)
    {
        var verifiedEmails = await db.UserIdentities
            .AsNoTracking()
            .Where(item => item.UserProfileId == userProfileId && item.EmailVerified)
            .Select(item => item.Email)
            .ToListAsync(cancellationToken);
        return verifiedEmails.Any(email => IsAllowedVerifiedEmail(email, emailVerified: true));
    }

    private bool IsAllowedVerifiedEmail(string? email, bool emailVerified) =>
        emailVerified &&
        !string.IsNullOrWhiteSpace(email) &&
        _allowedEmails.Contains(NormalizeEmail(email));

    private static HashSet<string> NormalizeAllowedEmails(IEnumerable<string> emails) =>
        emails
            .Where(email => !string.IsNullOrWhiteSpace(email))
            .Select(NormalizeEmail)
            .Where(email => !string.IsNullOrWhiteSpace(email))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
}

public sealed class EnvironmentAccessRequirement : IAuthorizationRequirement
{
    public static EnvironmentAccessRequirement Instance { get; } = new();

    private EnvironmentAccessRequirement()
    {
    }
}

public sealed class EnvironmentAccessAuthorizationHandler(
    EnvironmentAccessPolicy environmentAccessPolicy,
    IHttpContextAccessor httpContextAccessor, IOptions<AdminAccessOptions> adminOptions)
    : AuthorizationHandler<EnvironmentAccessRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        EnvironmentAccessRequirement requirement)
    {
        var http = httpContextAccessor.HttpContext;
        if (http is not null && AdminEndpoint.IsAdministrative(http) && AdminAccessHandler.IsAllowed(context.User, adminOptions.Value))
        {
            context.Succeed(requirement);
            return;
        }
        var cancellationToken = http?.RequestAborted ?? CancellationToken.None;
        if (await environmentAccessPolicy.IsPrincipalAllowedAsync(context.User, cancellationToken))
        {
            context.Succeed(requirement);
        }
    }
}
