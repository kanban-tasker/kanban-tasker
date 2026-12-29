using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace KanbanTasker.Api.BillingEvents;

public sealed class BillingProductEventAuthenticator(
    IOptions<BillingEventsOptions> options,
    ILogger<BillingProductEventAuthenticator> logger)
{
    private static readonly ConcurrentDictionary<string, ConfigurationManager<OpenIdConnectConfiguration>> OpenIdConfigurations = new();
    private readonly BillingEventsOptions _options = options.Value;

    public async Task<(bool Accepted, string? Error)> ValidateAsync(HttpRequest request, string rawBody, CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            return (false, "Billing product events are not enabled.");
        }

        return _options.AuthMode.Equals("Entra", StringComparison.OrdinalIgnoreCase)
            ? await ValidateEntraAsync(request, cancellationToken)
            : ValidateHmac(request, rawBody);
    }

    private (bool Accepted, string? Error) ValidateHmac(HttpRequest request, string rawBody)
    {
        if (string.IsNullOrWhiteSpace(_options.Hmac.Secret))
        {
            return (false, "Billing event HMAC secret is not configured.");
        }

        var timestampValue = request.Headers["X-Billing-Event-Timestamp"].ToString();
        var signatureValue = request.Headers["X-Billing-Event-Signature"].ToString();
        if (string.IsNullOrWhiteSpace(timestampValue) || string.IsNullOrWhiteSpace(signatureValue))
        {
            return (false, "Missing Billing event signature headers.");
        }

        if (!DateTimeOffset.TryParse(timestampValue, out var timestamp))
        {
            return (false, "Invalid Billing event timestamp.");
        }

        var skew = TimeSpan.FromSeconds(Math.Max(30, _options.TimestampSkewSeconds));
        if (DateTimeOffset.UtcNow - timestamp > skew || timestamp - DateTimeOffset.UtcNow > skew)
        {
            return (false, "Stale Billing event timestamp.");
        }

        var expectedBytes = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(_options.Hmac.Secret),
            Encoding.UTF8.GetBytes($"{timestampValue}.{rawBody}"));
        var expected = $"sha256={Convert.ToHexString(expectedBytes).ToLowerInvariant()}";
        var accepted = CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected),
            Encoding.UTF8.GetBytes(signatureValue.Trim()));
        return accepted ? (true, null) : (false, "Invalid Billing event signature.");
    }

    private async Task<(bool Accepted, string? Error)> ValidateEntraAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var authorization = request.Headers.Authorization.ToString();
        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "Missing bearer token.");
        }

        var validAudiences = BuildValidAudiences(_options.Entra);
        if (string.IsNullOrWhiteSpace(_options.Entra.TenantId) ||
            validAudiences.Count == 0 ||
            string.IsNullOrWhiteSpace(_options.Entra.RequiredRole))
        {
            return (false, "Billing event Entra validation is not configured.");
        }

        try
        {
            var manager = OpenIdConfigurations.GetOrAdd(
                _options.Entra.TenantId,
                tenantId => new ConfigurationManager<OpenIdConnectConfiguration>(
                    $"https://login.microsoftonline.com/{tenantId}/v2.0/.well-known/openid-configuration",
                    new OpenIdConnectConfigurationRetriever()));
            var configuration = await manager.GetConfigurationAsync(cancellationToken);
            var handler = new JsonWebTokenHandler();
            var result = await handler.ValidateTokenAsync(
                authorization["Bearer ".Length..].Trim(),
                new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuers =
                    [
                        $"https://login.microsoftonline.com/{_options.Entra.TenantId}/v2.0",
                        $"https://sts.windows.net/{_options.Entra.TenantId}/"
                    ],
                    ValidateAudience = true,
                    ValidAudiences = validAudiences,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKeys = configuration.SigningKeys
                });
            if (!result.IsValid)
            {
                return (false, "Invalid bearer token.");
            }

            var roles = result.ClaimsIdentity.Claims
                .Where(claim => claim.Type is "roles" or "role")
                .Select(claim => claim.Value);
            if (!roles.Contains(_options.Entra.RequiredRole, StringComparer.Ordinal))
            {
                return (false, "Bearer token is missing the required app role.");
            }

            return (true, null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Billing event Entra validation failed.");
            return (false, "Bearer token validation failed.");
        }
    }

    internal static IReadOnlyCollection<string> BuildValidAudiences(BillingEventsOptions.EntraOptions entraOptions)
    {
        var configuredAudiences = entraOptions.ValidAudiences
            .Select(audience => audience.Trim())
            .Where(audience => !string.IsNullOrWhiteSpace(audience))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (configuredAudiences.Length > 0)
        {
            return configuredAudiences;
        }

        return string.IsNullOrWhiteSpace(entraOptions.Audience)
            ? []
            : [entraOptions.Audience.Trim()];
    }
}
