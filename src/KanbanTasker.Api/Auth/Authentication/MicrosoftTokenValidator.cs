using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace KanbanTasker.Api.Auth;

public sealed class MicrosoftTokenValidator(IConfiguration configuration)
{
    private readonly ConfigurationManager<OpenIdConnectConfiguration> _configurationManager = new(
        $"{(configuration["AzureAd:Instance"] ?? "https://login.microsoftonline.com/").TrimEnd('/')}/{(configuration["AzureAd:TenantId"] ?? "common")}/v2.0/.well-known/openid-configuration",
        new OpenIdConnectConfigurationRetriever());

    public async Task<VerifiedProviderIdentity> ValidateAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            throw new UnauthorizedAccessException("Microsoft access token is required.");
        }

        var openIdConfig = await _configurationManager.GetConfigurationAsync(cancellationToken);
        var validAudiences = new[]
            {
                configuration["AzureAd:Audience"],
                configuration["AzureAd:ClientId"]
            }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var tokenValidation = new TokenValidationParameters
        {
            ValidateAudience = validAudiences.Length > 0,
            ValidAudiences = validAudiences,
            ValidateIssuer = true,
            IssuerValidator = ValidateIssuer,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = openIdConfig.SigningKeys,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(2)
        };

        var principal = new JwtSecurityTokenHandler().ValidateToken(accessToken, tokenValidation, out _);
        return MicrosoftIdentityReader.Read(new ClaimsPrincipal(principal));
    }

    private string ValidateIssuer(string issuer, SecurityToken token, TokenValidationParameters _)
    {
        if (token is not JwtSecurityToken jwt)
        {
            throw new SecurityTokenInvalidIssuerException("Microsoft token is not a JWT.");
        }

        var tenantId = jwt.Claims.FirstOrDefault(claim => claim.Type == "tid")?.Value;
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw new SecurityTokenInvalidIssuerException("Microsoft token issuer cannot be validated without a tenant id.");
        }

        var configuredTenant = configuration["AzureAd:TenantId"];
        if (!IsMultiTenantAuthority(configuredTenant) &&
            !tenantId.Equals(configuredTenant, StringComparison.OrdinalIgnoreCase))
        {
            throw new SecurityTokenInvalidIssuerException("Microsoft token tenant does not match the configured tenant.");
        }

        var expectedV2Issuer = $"https://login.microsoftonline.com/{tenantId}/v2.0";
        var expectedV1Issuer = $"https://sts.windows.net/{tenantId}/";
        if (issuer.Equals(expectedV2Issuer, StringComparison.OrdinalIgnoreCase) ||
            issuer.Equals(expectedV1Issuer, StringComparison.OrdinalIgnoreCase))
        {
            return issuer;
        }

        throw new SecurityTokenInvalidIssuerException("Microsoft token issuer is not trusted.");
    }

    private static bool IsMultiTenantAuthority(string? tenantId) =>
        string.IsNullOrWhiteSpace(tenantId) ||
        tenantId.Equals("common", StringComparison.OrdinalIgnoreCase) ||
        tenantId.Equals("organizations", StringComparison.OrdinalIgnoreCase) ||
        tenantId.Equals("consumers", StringComparison.OrdinalIgnoreCase);
}
