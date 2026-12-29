using KanbanTasker.Api.Ai.Region;
using KanbanTasker.Application.Ai.Region;
using System.Globalization;
using Asp.Versioning;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.AI.OpenAI;
using KanbanTasker.Api.Attachments;
using KanbanTasker.Api.Workspaces;
using KanbanTasker.Api.Auth;
using KanbanTasker.Api.Billing;
using KanbanTasker.Api.BillingEvents;
using KanbanTasker.Api.Diagnostics;
using KanbanTasker.Api.Email;
using KanbanTasker.Api.Feedback;
using KanbanTasker.Api.Hosting;
using KanbanTasker.Api.Identity;
using KanbanTasker.Api.MicrosoftTodo;
using KanbanTasker.Api.Notifications;
using KanbanTasker.Api.RateLimiting;
using KanbanTasker.Application;
using KanbanTasker.Application.Account;
using KanbanTasker.Application.Announcements;
using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Email;
using KanbanTasker.Application.Feedback;
using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Notifications;
using KanbanTasker.Application.Security;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Configuration;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.DataAccess.Repositories.Ef;
using KanbanTasker.Services.MicrosoftTodo;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Identity.Web;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using NLog.Web;
using KanbanTasker.Api.Mcp;
using KanbanTasker.Api.Mcp.Hosting;
using KanbanTasker.Api.Mcp.BrowserUi;
using Scalar.AspNetCore;
using System.Data;
using System.Text;
using Microsoft.Extensions.Options;

var migrateOnly = args is ["--community-migrate"];
if (!migrateOnly && args.Contains("--community-migrate"))
    throw new ArgumentException("Use --community-migrate alone. Provide configuration through the environment.");
var builder = WebApplication.CreateBuilder(migrateOnly ? Array.Empty<string>() : args);
var community = InstallProfile.Configure(builder);
var independentSignIn = community is null ? null :
    IndependentSignIn.Read(builder.Configuration, builder.Environment.IsDevelopment());
var authorities = builder.Configuration.GetSection($"Installation:Authorities:{builder.Environment.EnvironmentName}");
var requiresBilling = community == null || builder.Configuration["Installation:Profile"] == "SelfHostedWithBilling";
var communityBillingOrigin = requiresBilling && community != null ? builder.Configuration["Billing:BaseUrl"] : null;
builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);
builder.Logging.ClearProviders();
builder.Host.UseNLog();
if (community != null) builder.Logging.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning);

var hostingMode = HostingModeResolver.Resolve(
    builder.Configuration,
    builder.Environment.EnvironmentName);

var runtimeProfile = RuntimeProfileResolver.Resolve(builder.Configuration);
if (migrateOnly && (community == null || runtimeProfile.Runtime.Migrations != RuntimeMigrations.Explicit ||
                    runtimeProfile.Runtime.Topology != RuntimeTopology.Single ||
                    builder.Configuration.GetValue<bool>("Mcp:Enabled")))
    throw new InvalidOperationException("The one-shot runner requires single-host SelfHosted, explicit migrations and MCP off.");
builder.Services.AddSingleton(runtimeProfile);
builder.Services.AddSingleton(Options.Create(runtimeProfile.Runtime));
builder.Services.AddSingleton(Options.Create(runtimeProfile.SharedState));
builder.Services.AddSingleton<IRuntimeOwnershipRepository, EfRuntimeOwnershipRepository>();
builder.Services.AddStartupAdmissionTelemetry();
builder.Services.AddReminderAttemptEvidence(builder.Configuration);
builder.Services.AddSingleton<IRuntimeAdmissionRepository, EfRuntimeAdmissionRepository>();
builder.Services.AddSingleton(RuntimeAdmissionIdentityFactory.Create(builder.Configuration, runtimeProfile, builder.Environment.EnvironmentName));
builder.Services.AddSingleton<IBillingCacheGenerationRepository, EfBillingCacheGenerationRepository>();
builder.Services.AddSingleton<RuntimeAdmissionService>();
builder.Services.AddSingleton<IRuntimeAdmissionState>(serviceProvider => serviceProvider.GetRequiredService<RuntimeAdmissionService>());
builder.Services.AddHostedService(serviceProvider => serviceProvider.GetRequiredService<RuntimeAdmissionService>());
builder.Services.AddSingleton<RuntimeServingState>();
builder.Services.AddSingleton<RuntimeReadinessProbe>();
builder.Services.AddCapacityHumanPhase(builder.Configuration, builder.Environment.EnvironmentName);
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(30));

var reverseProxyOptions = builder.Services.AddTrustedForwarding(builder.Configuration);
builder.Services.AddHsts(options =>
{
    options.MaxAge = TimeSpan.FromDays(365);
    options.IncludeSubDomains = false;
    options.Preload = false;
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IActivityPlatformAccessor, ActivityPlatformAccessor>();
builder.Services.AddScoped<ICurrentUserAccessor, HttpCurrentUserAccessor>();
builder.Services.AddKanbanApplication();
builder.Services.AddScoped<EfAiAccountingRepository>();
builder.Services.AddScoped<KanbanTasker.Application.Ai.IAiAccountingPersistence, KanbanTasker.Api.Ai.AiAccountingPersistence>();
builder.Services.AddSingleton<KanbanTasker.Application.Ai.IAiDirectResponseProtector, KanbanTasker.Api.AI.DataProtectionAiDirectResponseProtector>();
builder.Services.AddScoped<KanbanTasker.Application.Paging.PagedCollectionService>();
builder.Services.AddScoped<KanbanTasker.Application.Paging.AiConversationReadService>();
builder.Services.AddScoped<IPagedCollectionRepository, EfPagedCollectionRepository>();
builder.Services.AddScoped<ITagCatalogRepository, EfTagCatalogRepository>();
builder.Services.AddScoped<IListItemTagProjectionRepository, EfListItemTagProjectionRepository>();
builder.Services.AddScoped<KanbanTasker.Application.Paging.ListItemTagProjectionProcessor>();
builder.Services.AddOptions<KanbanTasker.Application.Paging.ListItemTagProjectionOptions>()
    .Bind(builder.Configuration.GetSection(KanbanTasker.Application.Paging.ListItemTagProjectionOptions.SectionName))
    .Validate(options => options.IsValid(), "List tag projection batch options are invalid.")
    .ValidateOnStart();
builder.Services.AddScoped<KanbanTasker.Application.Paging.TagCatalogProcessor>();
builder.Services.AddOptions<KanbanTasker.Application.Paging.TagCatalogOptions>()
    .Bind(builder.Configuration.GetSection(KanbanTasker.Application.Paging.TagCatalogOptions.SectionName))
    .Validate(options => options.IsValid(), "Tag catalog batch options are invalid.")
    .ValidateOnStart();
builder.Services.AddScoped<IAiConversationReadRepository, EfAiConversationReadRepository>();
builder.Services.AddScoped<IListItemPositionRepository, EfListItemPositionRepository>();
builder.Services.AddScoped<KanbanTasker.Application.Paging.ListItemPositionService>();
builder.Services.AddScoped<ITaskStepPositionRepository, EfTaskStepPositionRepository>();
builder.Services.AddScoped<KanbanTasker.Application.Paging.TaskStepPositionService>();
builder.Services.AddScoped<IScheduleProjectionRepository, EfScheduleProjectionRepository>();
builder.Services.AddScoped<KanbanTasker.Application.Agenda.ScheduleProjectionService>();
builder.Services.AddScoped<KanbanTasker.Application.Agenda.ScheduleProjectionProcessor>();
builder.Services.AddOptions<KanbanTasker.Application.Agenda.ScheduleProjectionOptions>()
    .Bind(builder.Configuration.GetSection(KanbanTasker.Application.Agenda.ScheduleProjectionOptions.SectionName))
    .Validate(options => options.IsValid(), "Paging schedule projection limits are invalid.")
    .ValidateOnStart();
builder.Services.AddSingleton<KanbanTasker.Application.Paging.IPageCursorCodec, KanbanTasker.Api.Paging.DataProtectionPageCursorCodec>();
builder.Services
    .AddOptions<BillingOptions>()
    .Bind(builder.Configuration.GetSection("Billing"))
    .Validate(options => community == null ? options.Catalog?.IsValid() == true : options.Catalog == null,
        "Managed requires a complete Billing:Catalog policy. Independent installations use their own entitlement response.")
    .Validate(options => options.HasValidProductBinding(builder.Configuration.GetValue<bool>("BillingEvents:Enabled")),
        "Independent Billing event receivers require a single Billing:ProductCode (2–120 lowercase letters, digits or underscores). Managed uses its fixed product.")
    .Validate(options => options.Enabled == requiresBilling, "Billing configuration conflicts with the installation profile.")
    .Validate(options => options.MaximumConcurrentRequests is >= 1 and <= 1024
            && options.MaximumConcurrentDiagnostics is >= 1 and <= 1024,
        "Billing concurrency limits must be between 1 and 1024.")
    .Validate(options => options.MaximumResponseBytes is >= 1024 and <= 16 * 1024 * 1024,
        "Billing response size must be between 1 KiB and 16 MiB.")
    .Validate(
        options => communityBillingOrigin == null
            ? BillingEnvironmentPolicy.IsAllowed(builder.Environment.EnvironmentName, options, authorities["BillingOrigin"])
            : options.BaseUrl == communityBillingOrigin && string.IsNullOrWhiteSpace(options.TokenUrl),
        "Billing:BaseUrl does not match the Kanban deployment environment.")
    .Validate(
        options => BillingEnvironmentPolicy.AreReturnDestinationsAllowed(builder.Environment.EnvironmentName, options),
        "Billing return destinations must be configured for the actual hosting environment.")
    .ValidateOnStart();
builder.Services
    .AddOptions<BillingCheckoutReturnOptions>()
    .Bind(builder.Configuration.GetSection(BillingCheckoutReturnOptions.SectionName))
    .PostConfigure(options => options.TrustedScheme = authorities["CheckoutScheme"])
    .Validate(
        options => BillingCheckoutReturnEnvironmentPolicy.IsAllowed(builder.Environment.EnvironmentName, options, authorities["CheckoutScheme"]),
        "BillingCheckoutReturn:ProtocolScheme does not match the Kanban deployment environment.")
    .ValidateOnStart();
builder.Services
    .AddOptions<BillingUsageOptions>()
    .Bind(builder.Configuration.GetSection("Billing:Usage"))
    .Validate(
        options => new[] { "estimated", "shadow_actual", "actual" }.Contains(
            options.AiChatChargingMode.Trim(),
            StringComparer.OrdinalIgnoreCase),
        "Billing:Usage:AiChatChargingMode must be estimated, shadow_actual, or actual.")
    .Validate(options => options.AiChatWeightedTokenUnit > 0, "The AI weighted-token unit must be positive.")
    .Validate(options => options.AiChatMinimumCompletedCredits > 0, "The minimum completed AI charge must be positive.")
    .Validate(options => options.AiChatEstimatedOutputTokens is > 0 and <= 2_000, "The estimated AI output-token ceiling must be between 1 and 2,000.")
    .Validate(options => options.AiChatProviderInputOverheadTokens >= 0, "The AI provider-input overhead must not be negative.")
    .ValidateOnStart();
builder.Services.Configure<UserActivityOptions>(builder.Configuration.GetSection("UserActivity"));
builder.Services.Configure<WorkspaceLifecycleOptions>(builder.Configuration.GetSection("WorkspaceLifecycle"));
builder.Services.Configure<AttachmentOptions>(builder.Configuration.GetSection("Attachments"));
builder.Services.Configure<AttachmentStorageOptions>(builder.Configuration.GetSection("Attachments"));
builder.Services
    .AddOptions<NotificationOptions>()
    .Bind(builder.Configuration.GetSection("Notifications"))
    .Validate(options => FcmEnvironmentPolicy.IsAllowed(
            builder.Environment.EnvironmentName,
            options.Push.Fcm,
            builder.Configuration.GetSection(FcmAuthenticationOptions.SectionName)
                .Get<FcmAuthenticationOptions>() ?? new FcmAuthenticationOptions(),
            authorities["FcmProject"], authorities.GetSection("FcmAudiences").Get<string[]>()),
        "Notifications:Push:Fcm does not match the Kanban deployment environment.")
    .ValidateOnStart();
builder.Services
    .AddOptions<FcmAuthenticationOptions>()
    .Bind(builder.Configuration.GetSection(FcmAuthenticationOptions.SectionName));
builder.Services.Configure<AppAnnouncementOptions>(builder.Configuration.GetSection("Announcements"));
builder.Services.PostConfigure<AppAnnouncementOptions>(options =>
{
    options.AllowLocalHttpActionUrls = options.AllowLocalHttpActionUrls || builder.Environment.IsDevelopment();
});
builder.Services.Configure<FeedbackOptions>(builder.Configuration.GetSection("Feedback"));
builder.Services.Configure<EmailOptions>(builder.Configuration.GetSection("Email"));
builder.Services.Configure<BillingEventsOptions>(builder.Configuration.GetSection("BillingEvents"));
builder.Services.Configure<ApiRateLimitOptions>(builder.Configuration.GetSection("RateLimits"));
builder.Services.Configure<AbuseLoggingOptions>(builder.Configuration.GetSection("AbuseLogging"));
builder.Services.Configure<AccountSecurityAuditOptions>(builder.Configuration.GetSection("AccountSecurityAudit"));
builder.Services.Configure<KanbanTokenOptions>(builder.Configuration.GetSection("Authentication:KanbanTokens"));
builder.Services.Configure<BrowserSessionOptions>(builder.Configuration.GetSection(BrowserSessionOptions.SectionName));
builder.Services.AddOptions<AppleSignInOptions>()
    .Bind(builder.Configuration.GetSection("Authentication:AppleSignIn"))
    .Validate(options => LocalAcceptanceReturnPolicy.IsAllowed(builder.Environment.EnvironmentName,
        options.AllowedReturnUrls.Concat(options.AllowedReturnUrlPrefixes).Append(options.WinUiReturnUrl).Append(options.DefaultReactReturnUrl)),
        "Local acceptance authentication returns require Development.")
    .ValidateOnStart();
if (independentSignIn?.Apple == true)
    builder.Services.PostConfigure<AppleSignInOptions>(options => options.IndependentRegistration = true);
builder.Services.AddOptions<GoogleSignInOptions>()
    .Bind(builder.Configuration.GetSection(GoogleSignInOptions.SectionName))
    .Validate(options => LocalAcceptanceReturnPolicy.IsAllowed(builder.Environment.EnvironmentName,
        options.AllowedReturnUrls.Append(options.WinUiReturnUrl).Append(options.DefaultReactReturnUrl)),
        "Local acceptance authentication returns require Development.")
    .ValidateOnStart();
builder.Services.AddSingleton<IConfigurationManager<OpenIdConnectConfiguration>>(
    new ConfigurationManager<OpenIdConnectConfiguration>(
        "https://appleid.apple.com/.well-known/openid-configuration",
        new OpenIdConnectConfigurationRetriever()));
builder.Services.Configure<EnvironmentAccessOptions>(builder.Configuration.GetSection(EnvironmentAccessOptions.SectionName));
builder.Services.AddOptions<MicrosoftTodoOAuthOptions>()
    .Bind(builder.Configuration.GetSection("MicrosoftTodo:OAuth"))
    .Validate(options => LocalAcceptanceReturnPolicy.IsAllowed(builder.Environment.EnvironmentName,
        options.AllowedReturnUrls.Concat(options.AllowedReturnUrlPrefixes)),
        "Local acceptance Microsoft To Do returns require Development.")
    .ValidateOnStart();
builder.Services.PostConfigure<MicrosoftTodoOAuthOptions>(options =>
{
    options.Instance = string.IsNullOrWhiteSpace(options.Instance)
        ? builder.Configuration["AzureAd:Instance"] ?? "https://login.microsoftonline.com/"
        : options.Instance;
    options.TenantId = string.IsNullOrWhiteSpace(options.TenantId)
        ? builder.Configuration["AzureAd:TenantId"] ?? "common"
        : options.TenantId;
    options.ClientId = string.IsNullOrWhiteSpace(options.ClientId)
        ? builder.Configuration["AzureAd:ClientId"] ?? string.Empty
        : options.ClientId;
    options.ClientSecret = string.IsNullOrWhiteSpace(options.ClientSecret)
        ? builder.Configuration["AzureAd:ClientSecret"] ?? string.Empty
        : options.ClientSecret;
});
builder.Services.PostConfigure<KanbanTokenOptions>(options =>
{
    if (builder.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(options.SigningKey))
    {
        options.SigningKey = "development-only-kanban-session-signing-key-change-for-production";
    }
});
builder.Services.PostConfigure<BrowserSessionOptions>(options =>
{
    if (options.AllowedOrigins.Length == 0)
    {
        options.AllowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
    }

    if (builder.Environment.IsDevelopment())
    {
        if (options.AllowedOrigins.Length == 0)
        {
            options.AllowedOrigins = ["http://localhost:5173", "http://localhost:5174", "http://localhost:5175"];
        }

        if (string.IsNullOrWhiteSpace(options.CsrfSigningKey))
        {
            options.CsrfSigningKey = "development-only-browser-csrf-signing-key-change-for-production";
        }
    }
});
builder.Services.AddKanbanDataProtection(builder.Configuration);
builder.Services.AddScoped<IAppleDeletionReauthorizationGrantService, AppleDeletionReauthorizationGrantService>();
builder.Services.AddScoped<IdentityReauthorizationService>();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<AzureBlobAttachmentStorage>();
var useDisk = builder.Configuration["Attachments:Provider"] is "LocalFileSystem" or "S3Compatible";
if (useDisk)
{
    if (community == null || runtimeProfile.Runtime.Topology != RuntimeTopology.Single)
        throw new InvalidOperationException("Private transfers require single-host SelfHosted mode.");
    if (builder.Configuration["Attachments:Provider"] == "S3Compatible")
        builder.Services.AddSingleton<S3Objects>();
    builder.Services.AddSingleton(new DiskStorage.TransferOrigin(builder.Configuration, builder.Environment.IsDevelopment()));
    builder.Services.AddSingleton<DiskStorage>();
    builder.Services.AddSingleton<IAttachmentStorage>(sp => sp.GetRequiredService<DiskStorage>());
    builder.Services.AddSingleton<IWorkspaceExportArtifactStorage>(sp => sp.GetRequiredService<DiskStorage>());
    builder.Services.PostConfigure<AttachmentOptions>(o => o.SingleUploadThresholdBytes = o.MaxFileSizeBytes);
}
else
{
    builder.Services.AddSingleton<IAttachmentStorage>(serviceProvider =>
        serviceProvider.GetRequiredService<AzureBlobAttachmentStorage>());
    builder.Services.AddSingleton<IWorkspaceExportArtifactStorage>(serviceProvider =>
        serviceProvider.GetRequiredService<AzureBlobAttachmentStorage>().CreateExportArtifactStorage());
}
builder.Services.AddSingleton<IFeedbackImageProcessor, SkiaFeedbackImageProcessor>();
builder.Services.AddSingleton<ITransactionalEmailProviderSender, SmtpTransactionalEmailSender>();
builder.Services.AddSingleton<ITransactionalEmailProviderSender, PostmarkTransactionalEmailSender>();
builder.Services.AddSingleton<ITransactionalEmailSender, ConfiguredTransactionalEmailSender>();
builder.Services.AddSingleton<IEmailOutboxRepository, EfEmailOutboxRepository>();
builder.Services.AddSingleton<BillingProductEventAuthenticator>();
builder.Services.AddSingleton<IApiAbuseEventLogger, ApiAbuseEventLogger>();
builder.Services.AddScoped<IAccountSecurityRequestContextAccessor, HttpAccountSecurityRequestContextAccessor>();
builder.Services.AddKanbanBackgroundProcessing(
    hostingMode,
    builder.Environment.IsEnvironment("Testing"),
    runtimeProfile,
    string.Equals(builder.Configuration["Mcp:ReceiptMaintenance:Enabled"], "true", StringComparison.OrdinalIgnoreCase));
builder.Services.AddScoped<IPushDeliveryProvider, WebPushDeliveryProvider>();
builder.Services.AddSingleton<IWebPushSender, WebPushSender>();
builder.Services.AddHttpClient<ApnsDeliveryProvider>();
builder.Services.AddScoped<IPushDeliveryProvider>(serviceProvider =>
    serviceProvider.GetRequiredService<ApnsDeliveryProvider>());
builder.Services.AddHttpClient<WnsDeliveryProvider>();
builder.Services.AddScoped<IPushDeliveryProvider>(serviceProvider =>
    serviceProvider.GetRequiredService<WnsDeliveryProvider>());
builder.Services.AddSingleton<IFcmAccessTokenProvider, FcmAccessTokenProvider>();
builder.Services.AddSingleton<FcmAuthorityReadinessState>();
builder.Services.AddHostedService<FcmAuthorityStartupService>();
builder.Services.AddHttpClient<FcmDeliveryProvider>();
builder.Services.AddScoped<IPushDeliveryProvider>(serviceProvider =>
    serviceProvider.GetRequiredService<FcmDeliveryProvider>());
builder.Services.AddHttpClient<RemoteBillingGateway>();
if (requiresBilling && hostingMode.IsActive) builder.Services.AddHostedService<BillingTokenRefreshService>();
builder.Services.AddSingleton<IBillingGateway>(serviceProvider =>
{
    var options = serviceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<BillingOptions>>().Value;
    return options.Enabled
        ? serviceProvider.GetRequiredService<RemoteBillingGateway>()
        : new NullBillingGateway(community);
});

builder.Services.AddKanbanDbContextFactory(options =>
{
    var provider = builder.Configuration["Database:Provider"] ?? "Sqlite";
    options.Provider = runtimeProfile.DatabaseProvider;
    options.Budget = builder.Configuration.GetSection("Database:Budget").Get<DatabaseResourceBudget>() ?? new();

    options.ConnectionString = builder.Configuration.GetConnectionString(provider)
        ?? builder.Configuration.GetConnectionString(options.Provider.ToString())
        ?? string.Empty;
    options.MigrationsAssembly = builder.Configuration["Database:MigrationsAssembly"]
        ?? ResolveMigrationsAssembly(options.Provider);
});

builder.Services.Configure<AiRegionOptions>(builder.Configuration.GetSection(AiRegionOptions.SectionName));
builder.Services.AddSingleton<MaxMindCountryDatabase>();
if (community == null || community.AiEnabled)
{
    builder.Services.AddHostedService<CountryDatabaseSyncService>();
    builder.Services.AddHostedService(provider => provider.GetRequiredService<MaxMindCountryDatabase>());
}
builder.Services.AddScoped<IAiRegionContext, HttpAiRegionContext>();
builder.Services.AddScoped<IAiRegionalPolicy, ObservedAiRegionalPolicy>();
builder.Services.AddExceptionHandler<AiRegionExceptionHandler>();

builder.Services.Configure<OpenAiOptions>(builder.Configuration.GetSection("OpenAI"));
builder.Services.AddScoped<IAiProvider>(serviceProvider =>
{
    var options = serviceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<OpenAiOptions>>().Value;
    IAiProvider provider = community is { AiEnabled: false } || string.IsNullOrWhiteSpace(options.ApiKey)
        ? new NullAiProvider()
        : ActivatorUtilities.CreateInstance<OpenAiResponsesProvider>(serviceProvider);
    return new RegionGuardedAiProvider(provider, serviceProvider.GetRequiredService<IAiRegionalPolicy>());
});

var allowLocalDevAuth = builder.Environment.IsDevelopment() &&
                        builder.Configuration.GetValue("Authentication:AllowLocalDevAuth", false);

var authentication = builder.Services.AddAuthentication(options =>
{
    options.DefaultScheme = allowLocalDevAuth
        ? LocalDevelopmentAuthenticationHandler.SchemeName
        : "AppBearer";
});

authentication.AddScheme<AuthenticationSchemeOptions, BrowserSessionAuthenticationHandler>(
    BrowserSessionAuthenticationHandler.SchemeName,
    _ => { });

if (independentSignIn?.Oidc == true)
{
    builder.Services.AddSingleton<NativeSignIn>();
    authentication.AddCommunitySignIn(builder.Configuration, builder.Environment.IsDevelopment());
}

if (allowLocalDevAuth)
{
    authentication.AddScheme<AuthenticationSchemeOptions, LocalDevelopmentAuthenticationHandler>(
        LocalDevelopmentAuthenticationHandler.SchemeName,
        _ => { });
}
else
{
    authentication.AddPolicyScheme("AppBearer", "Kanban session or administrative bearer", options =>
    {
        options.ForwardDefaultSelector = context =>
        {
            if (AdminEndpoint.IsAdministrative(context))
            {
                return community != null && string.IsNullOrWhiteSpace(builder.Configuration["AzureAd:ClientId"]) ? "KanbanSession" : "MicrosoftBearer";
            }

            if (BrowserAuthRouteClassifier.IsSessionOnly(context.Request))
            {
                return BrowserSessionAuthenticationHandler.SchemeName;
            }

            var authorization = context.Request.Headers.Authorization.ToString();
            if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                return BrowserSessionAuthenticationHandler.SchemeName;
            }

            return "KanbanSession";
        };
    });

    authentication.AddJwtBearer("KanbanSession", options =>
    {
        var tokenOptions = builder.Configuration.GetSection("Authentication:KanbanTokens").Get<KanbanTokenOptions>() ?? new KanbanTokenOptions();
        if (builder.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(tokenOptions.SigningKey))
        {
            tokenOptions.SigningKey = "development-only-kanban-session-signing-key-change-for-production";
        }

        if (string.IsNullOrWhiteSpace(tokenOptions.SigningKey))
        {
            throw new InvalidOperationException("Authentication:KanbanTokens:SigningKey is required.");
        }

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = tokenOptions.Issuer,
            ValidateAudience = true,
            ValidAudience = tokenOptions.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(tokenOptions.SigningKey)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(1)
        };
    });

    if (community == null || !string.IsNullOrWhiteSpace(builder.Configuration["AzureAd:ClientId"]))
    {
        var identityBuilder = authentication.AddMicrosoftIdentityWebApi(
                builder.Configuration.GetSection("AzureAd"),
                jwtBearerScheme: "MicrosoftBearer")
            .EnableTokenAcquisitionToCallDownstreamApi();

        if (IdentityTokenCacheRegistration.RequiresDistributedCache(builder.Configuration, runtimeProfile))
        {
            identityBuilder.AddDistributedTokenCaches();
            builder.Services.AddSharedIdentityTokenCache(builder.Configuration, builder.Environment, runtimeProfile);
        }
        else
        {
            identityBuilder.AddInMemoryTokenCaches();
        }

        builder.Services.Configure<JwtBearerOptions>("MicrosoftBearer", options =>
        {
            var apiClientId = builder.Configuration["AzureAd:ClientId"];
            var apiAudience = builder.Configuration["AzureAd:Audience"];
            var validAudiences = new[] { apiAudience, apiClientId }
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (validAudiences.Length > 0)
            {
                options.TokenValidationParameters.ValidAudiences = validAudiences;
            }
        });
    }
}

builder.Services.Configure<AdminAccessOptions>(builder.Configuration.GetSection("Authentication:AdminAccess"));
builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, AdminAccessHandler>();
builder.Services.AddScoped<KanbanTasker.DataAccess.Repositories.Contracts.IAdminAuditContext, HttpAdminAuditContext>();
builder.Services.AddScoped<KanbanTasker.DataAccess.Repositories.Contracts.IAdminReadRepository, KanbanTasker.DataAccess.Repositories.Ef.EfAdminReadRepository>();
builder.Services.AddScoped<KanbanTasker.Application.Admin.AdminQueryService>();
builder.Services.AddScoped<KanbanTasker.DataAccess.Repositories.Contracts.IAdminObservabilityRepository, KanbanTasker.DataAccess.Repositories.Ef.EfAdminObservabilityRepository>();
builder.Services.AddScoped<KanbanTasker.Application.Admin.AdminObservabilityService>();
builder.Services.AddScoped<KanbanTasker.Api.Controllers.AdminRecoveryReadAdapter>();
builder.Services.AddScoped<KanbanTasker.DataAccess.Repositories.Contracts.IAdminFeedbackTriageRepository, KanbanTasker.DataAccess.Repositories.Ef.EfAdminFeedbackTriageRepository>();
builder.Services.AddScoped<KanbanTasker.Application.Admin.AdminFeedbackTriageService>();
builder.Services.AddSingleton<KanbanTasker.DataAccess.Repositories.Contracts.IAdminRuntimeInfo, AdminRuntimeInfo>();
builder.Services.AddScoped<KanbanTasker.DataAccess.Repositories.Contracts.IAdminSystemProbe, KanbanTasker.DataAccess.Repositories.Ef.AdminDatabaseProbe>();
builder.Services.AddScoped<KanbanTasker.DataAccess.Repositories.Contracts.IAdminSystemProbe, AdminBillingProbe>();
builder.Services.AddScoped<KanbanTasker.DataAccess.Repositories.Contracts.IAdminSystemProbe, AdminAttachmentStorageProbe>();
builder.Services.AddScoped<KanbanTasker.DataAccess.Repositories.Contracts.IAdminSystemProbe>(provider =>
    new AdminConfigurationProbe("hosting_mode", provider.GetRequiredService<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckService>()));
builder.Services.AddScoped<KanbanTasker.DataAccess.Repositories.Contracts.IAdminSystemProbe>(provider =>
    new AdminConfigurationProbe("fcm_authority", provider.GetRequiredService<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckService>(), provider.GetRequiredService<FcmAuthorityReadinessState>()));
builder.Services.AddScoped<KanbanTasker.Application.Admin.AdminSystemStatusService>();
builder.Services.AddScoped<KanbanTasker.Api.Controllers.AdminQueryExceptionFilter>();

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(BrowserSessionAuthenticationHandler.AuthorizationPolicyName, policy =>
    {
        policy.AuthenticationSchemes.Add(BrowserSessionAuthenticationHandler.SchemeName);
        policy.RequireAuthenticatedUser();
        policy.RequireAssertion(context =>
            context.User.Identity?.AuthenticationType == BrowserSessionAuthenticationHandler.SchemeName &&
            context.User.HasClaim(claim => claim.Type == "kt_uid") &&
            context.User.HasClaim(claim => claim.Type == BrowserSessionAuthenticationHandler.SessionKeyClaim));
        policy.AddRequirements(EnvironmentAccessRequirement.Instance);
    });

    var apiAccess = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .RequireAssertion(context =>
            context.User.Identity?.AuthenticationType == LocalDevelopmentAuthenticationHandler.SchemeName ||
            int.TryParse(context.User.FindFirst("kt_uid")?.Value, out var profileId) && profileId > 0)
        .AddRequirements(EnvironmentAccessRequirement.Instance)
        .Build();
    options.AddPolicy("ApiAccess", apiAccess);
    // Bare [Authorize] requires the same session as unannotated product routes.
    options.DefaultPolicy = apiAccess;

    options.AddPolicy("AdminAccess", policy =>
    {
        policy.RequireAuthenticatedUser();
        policy.RequireAssertion(context =>
            context.User.Identity?.AuthenticationType == LocalDevelopmentAuthenticationHandler.SchemeName ||
            context.User.Claims.Any(claim =>
                (claim.Type == "scp" || claim.Type == "http://schemas.microsoft.com/identity/claims/scope") &&
                claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("access_as_user")) ||
            context.User.Claims.Any(claim => claim.Type == "roles" && claim.Value == "access_as_user"));
        policy.AddRequirements(new AdminAccessRequirement());
        policy.AddRequirements(EnvironmentAccessRequirement.Instance);
    });
});

builder.Services.AddControllers(options =>
{
    if (independentSignIn is not null) options.Conventions.Add(independentSignIn);
    options.Conventions.Add(new ProductApiAuthorizationConvention());
    options.Filters.Add<RequestFailureEvidenceFilter>();
});
if (allowLocalDevAuth)
{
    builder.Services.AddScoped<IMicrosoftTodoGraphTokenProvider, UnavailableMicrosoftTodoGraphTokenProvider>();
}
else
{
    builder.Services.AddScoped<IMicrosoftTodoGraphTokenProvider, ConnectedMicrosoftTodoGraphTokenProvider>();
}
builder.Services.AddHttpClient<IMicrosoftTodoGraphClient, MicrosoftTodoGraphClient>();
builder.Services.AddHttpClient<MicrosoftTodoConnectionService>();
builder.Services.AddScoped<MicrosoftTodoCloudService>();
builder.Services.AddScoped<KanbanAuthService>();
builder.Services.AddScoped<BrowserSessionService>();
builder.Services.AddScoped<BrowserSessionAuthenticationHandler>();
builder.Services.AddScoped<EnvironmentAccessPolicy>();
builder.Services.AddScoped<IAuthorizationHandler, EnvironmentAccessAuthorizationHandler>();
builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, EnvironmentAccessAuthorizationResultHandler>();
builder.Services.AddSingleton<BrowserSessionCookieService>();
builder.Services.AddDurableAccountDeletion();
builder.Services.AddSingleton<BrowserCsrfService>();
builder.Services.AddSingleton<BrowserOriginValidator>();
builder.Services.AddScoped<BillingProductEventProcessor>();
builder.Services.AddScoped<AppleSignInService>();
builder.Services.AddScoped<IAppleTokenRevocationService>(serviceProvider =>
    serviceProvider.GetRequiredService<AppleSignInService>());
builder.Services.AddScoped<MicrosoftTokenValidator>();
builder.Services.AddScoped<GoogleSignInService>();

builder.Services.AddExceptionHandler<AccountDeletionExceptionHandler>();
builder.Services.AddScoped<KanbanTasker.DataAccess.Repositories.Contracts.IAccountDeletionAccessReader,
    KanbanTasker.DataAccess.Repositories.Ef.EfAccountDeletionAccessReader>();
builder.Services.AddExceptionHandler<WorkspaceAccessExceptionHandler>();
builder.Services.AddExceptionHandler<IdentityTokenCacheExceptionHandler>();
builder.Services.AddExceptionHandler<GoogleSignInUnavailableExceptionHandler>();
builder.Services.AddExceptionHandler<DatabaseAvailabilityExceptionHandler>();
builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        RequestFailureEvidence.Capture(context.HttpContext, context.ProblemDetails);
        context.ProblemDetails.Extensions["traceId"] = SafeTelemetry.TraceId(context.HttpContext);
        if (!builder.Environment.IsDevelopment() &&
            context.HttpContext.Response.StatusCode >= StatusCodes.Status500InternalServerError)
        {
            context.ProblemDetails.Title = "An unexpected error occurred.";
            context.ProblemDetails.Detail = "Try again later and provide the trace ID if the problem continues.";
        }
    };
});
ObservabilityConfigurator.Configure(builder);
builder.Services.AddSingleton<RequestFailureEvidenceEmitter>();
builder.Services.AddSingleton<RequestLifecycleEvidenceEmitter>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddApiVersioning(options =>
{
    options.DefaultApiVersion = new ApiVersion(1, 0);
    options.AssumeDefaultVersionWhenUnspecified = true;
    options.ReportApiVersions = true;
    options.ApiVersionReader = new UrlSegmentApiVersionReader();
}).AddMvc().AddApiExplorer(options =>
{
    options.GroupNameFormat = "'v'VVV";
    options.SubstituteApiVersionInUrl = true;
});

builder.Services.AddOpenApi("v1");
builder.Services
    .AddHealthChecks()
    .AddCheck<HostingModeHealthCheck>("hosting_mode", tags: ["ready"])
    .AddCheck<FcmAuthorityHealthCheck>("fcm_authority", tags: ["ready"]);
builder.Services.AddCors(options =>
{
    options.AddPolicy("ConfiguredOrigins", policy =>
    {
        var origins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        if (origins.Length == 0 && builder.Environment.IsDevelopment())
        {
            origins = ["http://localhost:5173", "http://localhost:5174", "http://localhost:5175", "https://localhost:7098"];
        }

        policy.WithOrigins(origins)
            .WithHeaders(
                "Authorization",
                "Content-Type",
                "X-Kanban-Csrf",
                "X-Kanban-Platform",
                "X-Kanban-Dev-User",
                "X-Kanban-Dev-UserProfileId")
            .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
            .WithExposedHeaders(SafeTelemetry.TraceHeader, "Retry-After", "ETag")
            .AllowCredentials();
    });
});
KanbanTasker.Api.SharedState.SharedStateRegistration.AddSharedInfrastructure(
    builder.Services, builder.Configuration, builder.Environment, runtimeProfile);

var mcpModule = builder.Services.AddConfiguredMcp(builder.Configuration, builder.Environment, runtimeProfile, hostingMode);
builder.Services.AddSingleton(mcpModule);
var app = builder.Build();
_ = app.Services.GetRequiredService<CapacityHumanPhasePolicy>();
app.Lifetime.ApplicationStopped.Register(mcpModule.Dispose);
app.Logger.LogInformation("MCP module registration: {ReasonCode}", mcpModule.Reason);
var mcpBrowserUi = app.CreateMcpBrowserUi(mcpModule);
app.Logger.LogInformation("MCP browser UI registration: {ReasonCode}", mcpBrowserUi.ReasonCode);

var browserSessionOptions = app.Services.GetRequiredService<IOptions<BrowserSessionOptions>>().Value;
var environmentAccessOptions = app.Services.GetRequiredService<IOptions<EnvironmentAccessOptions>>().Value;
var isNonProductionTestEnvironment = app.Environment.IsDevelopment() ||
                                     app.Environment.IsEnvironment("Testing");
if (!isNonProductionTestEnvironment &&
    (string.IsNullOrWhiteSpace(browserSessionOptions.CsrfSigningKey) ||
     Encoding.UTF8.GetByteCount(browserSessionOptions.CsrfSigningKey) < 32))
{
    throw new InvalidOperationException(
        "Authentication:BrowserSessions:CsrfSigningKey must contain at least 32 bytes outside Development or Testing.");
}
if (!isNonProductionTestEnvironment &&
    !browserSessionOptions.ProductionCookieName.StartsWith("__Host-", StringComparison.Ordinal))
{
    throw new InvalidOperationException("The production browser-session cookie must use the __Host- prefix.");
}
if (!environmentAccessOptions.Mode.Equals(EnvironmentAccessOptions.UnrestrictedMode, StringComparison.OrdinalIgnoreCase) &&
    !environmentAccessOptions.Mode.Equals(EnvironmentAccessOptions.EmailAllowlistMode, StringComparison.OrdinalIgnoreCase))
{
    throw new InvalidOperationException(
        $"Authentication:EnvironmentAccess:Mode must be '{EnvironmentAccessOptions.UnrestrictedMode}' or '{EnvironmentAccessOptions.EmailAllowlistMode}'.");
}
if (!isNonProductionTestEnvironment &&
    environmentAccessOptions.Mode.Equals(EnvironmentAccessOptions.EmailAllowlistMode, StringComparison.OrdinalIgnoreCase) &&
    !environmentAccessOptions.AllowedEmails.Any(email =>
        !string.IsNullOrWhiteSpace(EnvironmentAccessPolicy.NormalizeEmail(email))))
{
    throw new InvalidOperationException(
        "Authentication:EnvironmentAccess:AllowedEmails must contain at least one valid email when EmailAllowlist mode is enabled.");
}

var webPushConfiguration = app.Services.GetRequiredService<IOptions<NotificationOptions>>().Value.Push.WebPush;
var webPushStatus = WebPushConfigurationEvaluator.Evaluate(webPushConfiguration);
if (webPushStatus.IsEnabled && !webPushStatus.IsReady)
{
    app.Logger.LogWarning(
        "Web Push is enabled but unavailable because its configuration is invalid. ReasonCode={ReasonCode}",
        webPushStatus.ReasonCode);
}

var fcmConfiguration = app.Services.GetRequiredService<IOptions<NotificationOptions>>().Value.Push.Fcm;
var fcmStatus = FcmConfigurationEvaluator.Evaluate(fcmConfiguration);
if (fcmStatus.IsEnabled && !fcmStatus.IsReady)
{
    app.Logger.LogWarning(
        "FCM is enabled but unavailable because its configuration is invalid. ReasonCode={ReasonCode}",
        fcmStatus.ReasonCode);
}

if (reverseProxyOptions.Enabled)
{
    var resource = reverseProxyOptions.NormalizeAppServiceMcpForwarding ? mcpModule.Resource : null;
    StagingForwardingProbe.UseTrustedForwarding(app, app.Environment,
        resource is { Scheme: "https", IsDefaultPort: true } ? resource.IdnHost : null, authorities["ApiHost"]);
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference();
}
else
{
    app.UseHsts();
}

app.UseMiddleware<SafeRequestTelemetryMiddleware>();
app.UseExceptionHandler();
if (!app.Environment.IsDevelopment() || builder.Configuration.GetValue("Https:RedirectToHttps", false))
{
    app.UseHttpsRedirection();
}
app.Use(async (context, next) =>
{
    context.Response.Headers.TryAdd("X-Content-Type-Options", "nosniff");
    context.Response.Headers.TryAdd("X-Frame-Options", "DENY");
    context.Response.Headers.TryAdd("Referrer-Policy", "no-referrer");
    await next();
});
app.UseMiddleware<CapacityHumanPhaseMiddleware>();
app.UseMiddleware<RuntimeServingMiddleware>();
app.UseStaticFiles();
app.UseCors("ConfiguredOrigins");
app.Use(async (context, next) =>
{
    if (AdminEndpoint.IsAdministrative(context))
    {
        context.Response.Headers.CacheControl = "no-store";
    }

    await next();
});
app.UseMiddleware<RuntimeOwnershipMiddleware>();
app.UseMcpAdmission(mcpModule);
app.UseAuthentication();
app.UseMcpIdentity(mcpModule);
app.UseMiddleware<BrowserRequestSecurityMiddleware>();
app.UseMiddleware<RequestRateLimitingMiddleware>();
app.UseAuthorization();
app.UseMiddleware<AccountDeletionRequestMiddleware>();
app.UseMcpScopeChallenges(mcpModule);
app.MapRuntimeHealth();
app.MapMethods("/", mcpBrowserUi.IsAdmitted ? [HttpMethods.Get, HttpMethods.Head] : [HttpMethods.Get],
    (HttpContext context) => mcpBrowserUi.RootResult(context) ?? Results.Json(new
{
    message = "Welcome to Kanban Tasker API!",
    health = "/health",
    apiVersion = "v1"
})).AllowAnonymous();
mcpBrowserUi.Map(app);
if (requiresBilling) app.MapGet("/billing/checkout/return", RenderBillingCheckoutReturn).AllowAnonymous();
app.MapHealthChecks("/health", new HealthCheckOptions
{
    ResponseWriter = async (context, report) =>
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new
        {
            status = report.Status.ToString(),
            service = "Kanban Tasker API",
            hostingMode = hostingMode.Name,
            checkedAt = DateTimeOffset.UtcNow,
            checks = report.Entries.Select(entry => new
            {
                name = entry.Key,
                status = entry.Value.Status.ToString(),
                description = entry.Value.Description
            })
        });
    }
}).AllowAnonymous().DisableRateLimiting();
if (independentSignIn?.Oidc == true)
{
    app.MapGet("/signin/native", NativeSignIn.Start)
        .AllowAnonymous().RequireRateLimiting(ApiRateLimitPolicies.AuthSession);
    app.MapGet("/signin", () => Results.Challenge(authenticationSchemes: [CommunitySignIn.Scheme]))
        .AllowAnonymous().RequireRateLimiting(ApiRateLimitPolicies.AuthSession);
}
if (useDisk) app.MapPrivateTransfers();
app.MapControllers();
app.MapConfiguredMcp(mcpModule);

try
{
    using (var scope = app.Services.CreateScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<KanbanDbContext>();
        if (migrateOnly)
            await db.Database.MigrateAsync();
        else if (HostingDatabaseInitializationPolicy.ShouldApplyMigrations(hostingMode, runtimeProfile.Runtime.Migrations) &&
            builder.Configuration.GetValue("Database:EnsureCreated", false))
        {
            if (await db.Database.EnsureCreatedAsync())
            {
                foreach (var command in KanbanTasker.DataAccess.Queries.CollectionRevisionTriggersV1.Create(db.Database.ProviderName!))
                {
                    await db.Database.ExecuteSqlRawAsync(command);
                }
                if (db.Database.IsNpgsql())
                    foreach (var command in KanbanTasker.DataAccess.Queries.PostgresCollectionRevisionTriggersV2.Install())
                        await db.Database.ExecuteSqlRawAsync(command);
                foreach (var command in KanbanTasker.DataAccess.Queries.CollectionRevisionTombstonesV3.Install(db.Database.ProviderName!))
                    await db.Database.ExecuteSqlRawAsync(command);
                foreach (var command in KanbanTasker.DataAccess.Queries.ScheduleProjectionBudgetTriggersV1.Create(db.Database.ProviderName!))
                {
                    await db.Database.ExecuteSqlRawAsync(command);
                }
                foreach (var command in KanbanTasker.DataAccess.Queries.TaskDueSortSqlV1.Create(db.Database.ProviderName!))
                {
                    await db.Database.ExecuteSqlRawAsync(command);
                }
                foreach (var command in KanbanTasker.DataAccess.Queries.TagCatalogTriggersV1.Create(db.Database.ProviderName!))
                {
                    await db.Database.ExecuteSqlRawAsync(command);
                }
                foreach (var command in KanbanTasker.DataAccess.Queries.ListItemTagProjectionTriggersV1.Create(db.Database.ProviderName!))
                {
                    await db.Database.ExecuteSqlRawAsync(command);
                }
            }
        }
        else if (HostingDatabaseInitializationPolicy.ShouldApplyMigrations(hostingMode, runtimeProfile.Runtime.Migrations))
        {
            await db.Database.MigrateAsync();
        }

        await KanbanTasker.DataAccess.Queries.MappedSchemaCompatibility.RequireAsync(db);
        await RuntimeProtocol.RequireCompatibleAsync(db, runtimeProfile);
        if (runtimeProfile.Runtime.Migrations == RuntimeMigrations.Explicit)
        {
            await SchemaCompatibilityValidator.RequireAppliedMigrationsAsync(db);
        }
        await KanbanTasker.Api.SharedState.PostgresSharedStateRegistration.RequireSchemaAsync(scope.ServiceProvider, runtimeProfile);
    }

    if (migrateOnly)
    {
        await app.DisposeAsync();
        return;
    }
    await app.ApplyLocalMcpMigrationsAsync(mcpModule, hostingMode, runtimeProfile);

    app.Services.GetRequiredService<RuntimeServingState>().MarkInitialized();
    SafeTelemetry.RecordStartup("success");
    app.Run();
}
catch (Exception ex)
{
    SafeTelemetry.RecordStartup("terminal_failure");
    SafeStartupFailureWriter.Write(ex);
    throw;
}

static IResult RenderBillingCheckoutReturn(
    HttpContext context,
    IOptions<BillingCheckoutReturnOptions> checkoutReturnOptions)
{
    var query = context.Request.Query;
    var portal = query["billing_portal"];
    if (portal.Count > 1 || (portal.Count == 1 && (portal[0] != "return" ||
        query.ContainsKey("result") || query.ContainsKey("session_id") || query.ContainsKey("provider"))))
    {
        return Results.BadRequest("Invalid billing portal return.");
    }
    var isPortal = portal.Count == 1;
    var result = query["result"].ToString();
    var isCancel = string.Equals(result, "cancel", StringComparison.OrdinalIgnoreCase);
    var provider = query["provider"].ToString();
    var sessionId = query["session_id"].ToString();
    var returnTarget = NormalizeCheckoutReturnTarget(query["return_to"].ToString());
    var billingAttempts = query["billingAttempt"];
    var billingAttempt = billingAttempts.Count == 0 ? null : billingAttempts.ToString();
    if (billingAttempts.Count > 1 || (billingAttempt is not null &&
        (!Guid.TryParseExact(billingAttempt, "N", out var attemptId) || attemptId.ToString("N") != billingAttempt)))
        return Results.BadRequest("Invalid billing return correlation.");
    var nonce = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
    var trustedScheme = checkoutReturnOptions.Value.TrustedScheme;
    var deepLink = isPortal
        ? BillingCheckoutReturnLink.CreatePortal(checkoutReturnOptions.Value.ProtocolScheme, billingAttempt, trustedScheme)
        : BillingCheckoutReturnLink.Create(
        checkoutReturnOptions.Value.ProtocolScheme,
        isCancel,
        provider,
        sessionId,
        returnTarget,
        billingAttempt, trustedScheme);

    string title;
    if (isPortal)
    {
        title = "Return from billing";
    }
    else if (isCancel)
    {
        title = "Checkout canceled";
    }
    else
    {
        title = "Confirming checkout";
    }
    var message = isCancel
        ? "Returning you to Kanban Tasker."
        : "Opening Kanban Tasker to refresh your billing status.";
    var encodedDeepLink = System.Net.WebUtility.HtmlEncode(deepLink);
    var encodedTitle = System.Net.WebUtility.HtmlEncode(title);
    var encodedMessage = System.Net.WebUtility.HtmlEncode(message);
    var encodedNonce = System.Net.WebUtility.HtmlEncode(nonce);

    context.Response.Headers["Content-Security-Policy"] =
        $"default-src 'none'; script-src 'nonce-{nonce}'; style-src 'nonce-{nonce}'; img-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";

    var html = $$"""
<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>{{encodedTitle}} - Kanban Tasker</title>
  <style nonce="{{encodedNonce}}">
    :root { color-scheme: dark light; font-family: "Segoe UI", system-ui, -apple-system, BlinkMacSystemFont, sans-serif; }
    body { margin: 0; min-height: 100vh; display: grid; place-items: center; background: #111827; color: #f8fafc; }
    main { width: min(560px, calc(100vw - 32px)); padding: 32px; border: 1px solid #334155; border-radius: 16px; background: #1f2937; box-shadow: 0 24px 64px rgb(0 0 0 / 35%); }
    .mark { width: 48px; height: 48px; display: block; object-fit: contain; margin-bottom: 20px; }
    h1 { margin: 0 0 8px; font-size: 1.55rem; line-height: 1.2; }
    p { margin: 0 0 18px; color: #cbd5e1; line-height: 1.55; }
    a { display: inline-flex; align-items: center; justify-content: center; min-height: 42px; padding: 0 18px; border-radius: 10px; color: white; background: #2563eb; text-decoration: none; font-weight: 600; }
    .hint { margin-top: 18px; font-size: .9rem; color: #94a3b8; }
    @media (prefers-color-scheme: light) {
      body { background: #f8fafc; color: #0f172a; }
      main { background: white; border-color: #cbd5e1; box-shadow: 0 24px 64px rgb(15 23 42 / 14%); }
      p { color: #475569; }
      .hint { color: #64748b; }
    }
  </style>
</head>
<body>
  <main>
    <h1>{{encodedTitle}}</h1>
    <p>{{encodedMessage}}</p>
    <a id="openApp" href="{{encodedDeepLink}}">Open Kanban Tasker</a>
    <p class="hint">You can close this tab after Kanban Tasker opens. If it does not open automatically, use the button above.</p>
  </main>
  <script nonce="{{encodedNonce}}">
    window.setTimeout(function () {
      window.location.href = document.getElementById('openApp').href;
    }, 250);
  </script>
</body>
</html>
""";

    return Results.Content(html, "text/html; charset=utf-8");
}

static string NormalizeCheckoutReturnTarget(string? value) =>
    value?.Equals("ai_assistant", StringComparison.OrdinalIgnoreCase) == true
    || value?.Equals("ai", StringComparison.OrdinalIgnoreCase) == true
        ? "ai_assistant"
        : "settings";

static string ResolveMigrationsAssembly(KanbanDatabaseProvider provider) => provider switch
{
    KanbanDatabaseProvider.Postgres => "KanbanTasker.DataAccess.Migrations.Postgres",
    KanbanDatabaseProvider.SqlServer => "KanbanTasker.DataAccess.Migrations.SqlServer",
    _ => "KanbanTasker.DataAccess.Migrations.Sqlite"
};

public partial class Program;
