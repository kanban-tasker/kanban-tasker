using System.Security.Cryptography.X509Certificates;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.DataAccess.Mcp;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.JsonWebTokens;
using OpenIddict.Validation.AspNetCore;
using OpenIddict.Server;
using OpenIddict.Validation;

namespace KanbanTasker.Api.Mcp.Authentication;

/// <summary>
/// Protocol registration only. The composition root must first validate module configuration,
/// provider, key ownership and pre-authentication admission, then map the protected surface.
/// </summary>
public static class McpOAuthRegistration
{
    public static IServiceCollection AddMcpOAuth(
        this IServiceCollection services,
        McpOptions options,
        X509Certificate2 signingCertificate,
        X509Certificate2 encryptionCertificate,
        bool allowLoopbackDevelopment = false)
        => services.AddMcpOAuthKeyRing(options, [signingCertificate], [encryptionCertificate], allowLoopbackDevelopment);

    public static IServiceCollection AddMcpOAuthKeyRing(
        this IServiceCollection services,
        McpOptions options,
        IReadOnlyList<X509Certificate2> signingCertificates,
        IReadOnlyList<X509Certificate2> encryptionCertificates,
        bool allowLoopbackDevelopment = false)
    {
        if (!options.Enabled || !options.OAuthEnabled)
        {
            return services;
        }

        if (!options.HasValidAuthority(allowLoopbackDevelopment))
        {
            throw new InvalidOperationException("MCP requires configured issuer, resource, continuation and recovery epoch.");
        }

        if (!options.HasValidAccessTokenLifetime())
        {
            throw new InvalidOperationException("MCP access tokens require a supported short lifetime.");
        }

        services.AddScoped<KanbanTasker.Api.Mcp.Admission.McpOAuthUserAdmission>();
        services.AddScoped<McpGrantRevocationStore>();
        services.AddSingleton<KanbanTasker.Api.Mcp.Clients.McpClientMetadataVerifier>();
        services.AddScoped<McpGrantUsageStore>();
        services.AddScoped<McpAuthorizationRevocation>();
        services.AddScoped<McpAuthorizationTransactionStore>();
        services.AddScoped<McpAuthorizationTransactions>();
        services.AddScoped<McpConsentApproval>();
        services.AddScoped<McpConsentGrantWriter>();
        services.AddScoped<McpBrowserSessionGuard>();
        services.AddSingleton<McpBrowserBinding>();
        services.AddScoped<KanbanTasker.Api.Mcp.Consent.McpAuthorizationEndpoint>();
        services.AddScoped<KanbanTasker.Api.Mcp.Consent.McpConnectionsEndpoint>();
        services.AddScoped<ConnectedAppManagement>();
        services.AddScoped<IConnectedAppStore, KanbanTasker.Api.Mcp.Authorization.McpConnectedApps>();
        services.AddScoped<McpConnectedAppStore>();
        services.AddOpenIddict()
            .AddCore(core =>
            {
                core.UseEntityFrameworkCore().UseDbContext<McpDbContext>();
                core.ReplaceApplicationManager(typeof(KanbanTasker.Api.Mcp.Clients.McpApplicationManager<>));
                core.DisableEntityCaching();
            })
            .AddServer(server =>
            {
                server.SetIssuer(new Uri(options.Issuer));
                server.SetAuthorizationEndpointUris(McpProtocolSurface.Authorize);
                server.SetTokenEndpointUris(McpProtocolSurface.Token);
                server.SetRevocationEndpointUris(McpProtocolSurface.Revocation);
                server.SetConfigurationEndpointUris(McpProtocolSurface.AuthorizationMetadata);
                server.SetJsonWebKeySetEndpointUris(McpProtocolSurface.JsonWebKeys);
                server.AddEventHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>(handler => handler
                    .UseInlineHandler(context =>
                    {
                        context.Metadata["client_id_metadata_document_supported"] = true;
                        return ValueTask.CompletedTask;
                    }).SetOrder(int.MaxValue - 1000));
                server.AddEventHandler<OpenIddictServerEvents.ProcessRequestContext>(handler => handler
                    .UseScopedHandler<McpProtocolAdmissionHandler>()
                    .SetOrder(OpenIddictServerHandlers.InferEndpointType.Descriptor.Order + 500));
                server.AddEventHandler<OpenIddictServerEvents.ValidateAuthorizationRequestContext>(handler => handler
                    .UseScopedHandler<McpAuthorizationRequestPolicy>()
                    .SetOrder(int.MaxValue - 100_000));
                server.AddEventHandler<OpenIddictServerEvents.ExtractAuthorizationRequestContext>(handler => handler
                    .UseScopedHandler<McpAuthorizationResumeHandler>()
                    .SetOrder(OpenIddict.Server.AspNetCore.OpenIddictServerAspNetCoreHandlers
                        .ExtractGetOrPostRequest<OpenIddictServerEvents.ExtractAuthorizationRequestContext>.Descriptor.Order + 500));
                server.AddEventHandler<OpenIddictServerEvents.HandleTokenRequestContext>(handler => handler
                    .UseScopedHandler<McpTokenExchangeHandler>()
                    .SetOrder(OpenIddictServerHandlers.Exchange.AttachPrincipal.Descriptor.Order + 500));
                server.AddEventHandler<OpenIddictServerEvents.HandleRevocationRequestContext>(handler => handler
                    .UseScopedHandler<McpTokenRevocationHandler>()
                    .SetOrder(OpenIddictServerHandlers.Revocation.AttachPrincipal.Descriptor.Order + 500));
                server.RemoveEventHandler(OpenIddictServerHandlers.RedeemTokenEntry.Descriptor);
                server.AddEventHandler<OpenIddictServerEvents.ProcessSignInContext>(handler => handler
                    .UseScopedHandler<McpTokenRedemptionHandler>()
                    .SetOrder(OpenIddictServerHandlers.RedeemTokenEntry.Descriptor.Order));
                server.AddEventHandler<OpenIddictServerEvents.ValidateTokenContext>(handler => handler
                    .UseScopedHandler<McpRefreshReplayHandler>()
                    .SetOrder(OpenIddictServerHandlers.Protection.ValidateTokenEntry.Descriptor.Order - 100));

                server.AllowAuthorizationCodeFlow();
                server.AllowRefreshTokenFlow();
                server.RequireProofKeyForCodeExchange();
                server.Configure(configuration =>
                {
                    configuration.CodeChallengeMethods.Clear();
                    configuration.CodeChallengeMethods.Add(OpenIddict.Abstractions.OpenIddictConstants.CodeChallengeMethods.Sha256);
                    configuration.PromptValues.Clear();
                    configuration.PromptValues.Add(McpAuthorizationRequestPolicy.ExplicitConsentPrompt);
                });
                server.RegisterScopes([.. DelegatedScopes.All, McpConnectionConsent.Scope]);
                server.RegisterResources(options.Resource);

                server.SetAuthorizationCodeLifetime(TimeSpan.FromMinutes(2));
                server.SetAccessTokenLifetime(TimeSpan.FromSeconds(options.AccessTokenLifetimeSeconds));
                server.SetRefreshTokenLifetime(TimeSpan.FromDays(30));
                server.SetRefreshTokenReuseLeeway(TimeSpan.Zero);
                foreach (var certificate in signingCertificates)
                {
                    server.AddSigningCertificate(certificate);
                }

                foreach (var certificate in encryptionCertificates)
                {
                    server.AddEncryptionCertificate(certificate);
                }

                server.UseAspNetCore()
                    .EnableAuthorizationEndpointPassthrough();
                server.Configure(configuration =>
                {
                    // The reviewed client registry supports public clients with PKCE only.
                    // Apply after the host adapter, which adds its own authentication defaults.
                    configuration.ClientAuthenticationMethods.Clear();
                    configuration.ClientAuthenticationMethods.Add(OpenIddict.Abstractions.OpenIddictConstants.ClientAuthenticationMethods.None);
                });
            })
            .AddValidation(validation =>
            {
                validation.UseLocalServer();
                validation.UseAspNetCore()
                    .DisableAccessTokenExtractionFromQueryString()
                    .DisableAccessTokenExtractionFromBodyForm();
                validation.AddAudiences(options.Resource);
                validation.EnableTokenEntryValidation();
                validation.EnableAuthorizationEntryValidation();
                validation.AddEventHandler<OpenIddictValidationEvents.ProcessChallengeContext>(handler => handler
                    .UseInlineHandler(context =>
                    {
                        if (string.IsNullOrEmpty(context.Response.Scope))
                            context.Response.Scope = McpConnectionConsent.Scope;
                        context.Response["resource_metadata"] = new Uri(new Uri(options.Issuer),
                            McpProtocolSurface.ResourceMetadata).AbsoluteUri;
                        return ValueTask.CompletedTask;
                    })
                    .SetOrder(OpenIddictValidationHandlers.AttachCustomChallengeParameters.Descriptor.Order + 500));
                validation.Configure(configuration =>
                {
                    var parameters = configuration.TokenValidationParameters;
                    parameters.ClockSkew = TimeSpan.FromSeconds(30);
                    parameters.ValidIssuers = [options.Issuer];
                    parameters.ValidAlgorithms = [SecurityAlgorithms.RsaSha256, SecurityAlgorithms.Aes256CbcHmacSha512];
                    parameters.AlgorithmValidator = (algorithm, _, token, _) =>
                        token is JsonWebToken { IsEncrypted: true } encrypted
                            ? algorithm == SecurityAlgorithms.Aes256CbcHmacSha512 && encrypted.Alg == SecurityAlgorithms.RsaOAEP
                            : algorithm == SecurityAlgorithms.RsaSha256;
                    parameters.RequireSignedTokens = true;

                    // Validate the signed lifetime before stored-entry properties are restored.
                    // Both the credential and its authoritative database entry must remain valid.
                    parameters.ValidateLifetime = true;
                    parameters.RequireExpirationTime = true;
                });
            });

        // Adding a named validator must never replace the existing AppBearer defaults.
        services.AddAuthentication().AddPolicyScheme(McpAuthentication.Scheme, null, scheme =>
        {
            scheme.ForwardDefault = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme;
        });

        services.AddAuthorization(authorization => authorization.AddPolicy(McpAuthentication.Policy, policy =>
        {
            policy.AddAuthenticationSchemes(McpAuthentication.Scheme);
            policy.RequireAuthenticatedUser();
        }));

        return services;
    }
}
