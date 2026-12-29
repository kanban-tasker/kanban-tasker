using KanbanTasker.Application.Security;
using KanbanTasker.DataAccess;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Application.Identity;

public sealed record StoreReviewUserResolution(int UserProfileId, IReadOnlyList<string> Providers);

public interface IStoreReviewUserResolver
{
    Task<StoreReviewUserResolution> ResolveByVerifiedEmailAsync(
        string verifiedEmail,
        string correlationId,
        CancellationToken cancellationToken = default);
}

public sealed class StoreReviewUserResolver(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IAccountSecurityAuditWriter auditWriter,
    TimeProvider timeProvider) : IStoreReviewUserResolver
{
    public async Task<StoreReviewUserResolution> ResolveByVerifiedEmailAsync(
        string verifiedEmail,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeEmail(verifiedEmail);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var matches = await db.UserIdentities
            .AsNoTracking()
            .Where(identity => identity.EmailVerified && identity.Email.ToUpper() == normalized)
            .Select(identity => new { identity.UserProfileId, identity.Provider })
            .ToListAsync(cancellationToken);

        if (matches.Count == 0)
        {
            throw new KeyNotFoundException("No user has that exact verified identity email.");
        }

        var profileIds = matches.Select(match => match.UserProfileId).Distinct().ToArray();
        if (profileIds.Length != 1)
        {
            throw new InvalidOperationException("The verified identity email is ambiguous and requires operator review.");
        }

        var providers = matches
            .Select(match => match.Provider.Trim().ToLowerInvariant())
            .Where(provider => provider.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(provider => provider, StringComparer.Ordinal)
            .ToArray();

        await auditWriter.RecordAsync(new AccountSecurityAuditEvent(
            profileIds[0],
            "admin_store_review_user_resolved",
            "succeeded",
            "admin",
            string.Empty,
            false,
            null,
            timeProvider.GetUtcNow(),
            AccountSecurityRequestContext.Empty,
            correlationId,
            new Dictionary<string, string?>
            {
                ["match_kind"] = "exact_verified_identity",
                ["provider_count"] = providers.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)
            }), cancellationToken);

        return new StoreReviewUserResolution(profileIds[0], providers);
    }

    private static string NormalizeEmail(string value)
    {
        var normalized = value.Trim();
        if (normalized.Length is < 3 or > 320 ||
            !normalized.Contains('@', StringComparison.Ordinal) ||
            normalized.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException("A valid exact email address is required.", nameof(value));
        }

        return normalized.ToUpperInvariant();
    }
}
