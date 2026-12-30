using KanbanTasker.Api.Attachments;
using KanbanTasker.Api.Billing;
using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Billing;

namespace KanbanTasker.Api.Hosting;

public static class InstallProfile
{
    internal static void ConfigureLocalStoreGoogle(IConfiguration config)
    {
        // A local store rehearsal uses a separate Google registration. Never send the
        // normal Development broker credential with the rehearsal client ID.
        if (config.GetValue<bool>("Publisher:PlayLocal"))
        {
            var client = config["Publisher:PlayLocalGoogleClientId"];
            var parties = config.GetSection("Publisher:PlayLocalGoogleParties").Get<string[]>();
            if (string.IsNullOrWhiteSpace(client) || parties is not { Length: 2 } ||
                parties.Any(string.IsNullOrWhiteSpace) || parties.Append(client).Distinct(StringComparer.Ordinal).Count() != 3 ||
                config.GetSection("Authentication:Google:AllowedAuthorizedPartyClientIds")
                    .GetChildren().Any(item => item.Key is not ("0" or "1")))
                throw new InvalidOperationException("Choose the complete local store Google profile.");

            config["Authentication:Google:Enabled"] = "true";
            config["Authentication:Google:ServerClientId"] = client;
            config["Authentication:Google:ServerClientSecret"] = config["Publisher:PlayLocalGoogleServerClientSecret"] ?? "";
            for (var i = 0; i < parties.Length; i++)
                config[$"Authentication:Google:AllowedAuthorizedPartyClientIds:{i}"] = parties[i];
        }
    }

    public static CommunityFeatures? Configure(WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
#if PUBLISHER_DEVELOPMENT
        if (!builder.Environment.IsDevelopment())
            throw new InvalidOperationException("Publisher workstation settings require Development.");
        var folder = Path.Combine(AppContext.BaseDirectory, "publisher");
        config.AddJsonFile(Path.Combine(folder, "appsettings.json"), false, false)
              .AddJsonFile(Path.Combine(folder, "policy.json"), false, false)
              .AddJsonFile(Path.Combine(folder, "appsettings.Development.json"), false, false);
#endif
        if (builder.Environment.IsDevelopment())
        {
            config.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false)
                .AddUserSecrets<Program>(optional: true, reloadOnChange: false)
                .AddEnvironmentVariables();
        }

#if PUBLISHER_DEVELOPMENT
        ConfigureLocalStoreGoogle(config);
        if (config["Installation:Profile"] != "Managed" ||
            !Uri.TryCreate(config["Billing:BaseUrl"], UriKind.Absolute, out var localBilling) || !localBilling.IsLoopback ||
            !BillingEnvironmentPolicy.IsAllowed("Development", new BillingOptions
            {
                Enabled = true,
                BaseUrl = localBilling.OriginalString,
                TokenUrl = config["Billing:TokenUrl"]
            }))
            throw new InvalidOperationException("Publisher development requires Managed with local Billing endpoints.");
#endif
        if (config["Installation:Profile"] == "Managed")
        {
            if (!config.GetValue<bool>("Billing:Enabled") || config.GetValue<bool>("Authentication:AllowLocalDevAuth"))
                throw new InvalidOperationException("Managed installations require Billing and provider sign-in.");
            return null;
        }
        var connected = config["Installation:Profile"] == "SelfHostedWithBilling";
        // A platform host needs the managed proxy and key persistence policy.
        // A storage account alone does not imply App Service hosting.
        if (AppServiceDataProtection.HasAppServiceMarker(config) ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBSITE_SITE_NAME")))
            throw new InvalidOperationException("Self-hosted API profiles cannot run on Azure App Service. Azure Blob Storage is supported on a separate API host.");
        if ((!connected && config["Installation:Profile"] != "SelfHosted") ||
            config.GetValue<bool?>("Billing:Enabled") != connected ||
            config.GetValue<bool>("Authentication:AllowLocalDevAuth"))
            throw new InvalidOperationException("Select an explicit installation profile. Select SelfHosted to disable Billing, or SelfHostedWithBilling to require it.");
        if (connected && (string.IsNullOrWhiteSpace(config["Billing:ClientId"]) ||
            string.IsNullOrWhiteSpace(config["Billing:ClientSecret"]) ||
            !string.IsNullOrWhiteSpace(config["Billing:TokenUrl"]) ||
            !Uri.TryCreate(config["Billing:BaseUrl"], UriKind.Absolute, out var billing) ||
            billing.UserInfo.Length != 0 || billing.GetLeftPart(UriPartial.Authority) != config["Billing:BaseUrl"]?.TrimEnd('/') ||
            (billing.Scheme != "https" && !(builder.Environment.IsDevelopment() && billing.IsLoopback && billing.Scheme == "http"))))
            throw new InvalidOperationException("Connected installations require a dedicated secure Billing origin and client credentials.");
        if (config["Authentication:EnvironmentAccess:Mode"] != "EmailAllowlist")
            throw new InvalidOperationException("Configure an email allowlist before opening registration.");
        foreach (var key in new[] { "Authentication:KanbanTokens:SigningKey", "Authentication:BrowserSessions:CsrfSigningKey" })
            if (string.IsNullOrWhiteSpace(config[key]) || config[key]!.Length < 32)
                throw new InvalidOperationException($"Set a private random value of at least 32 characters for {key}.");
        if (config["Authentication:KanbanTokens:SigningKey"] == config["Authentication:BrowserSessions:CsrfSigningKey"])
            throw new InvalidOperationException("Use distinct session and CSRF keys.");
        if (config.GetValue<bool>("Email:Enabled"))
        {
            foreach (var key in new[] { "Email:FromAddress", "Email:ReplyToAddress", "Email:SupportEmail", "Feedback:SupportEmail" })
                if (!System.Net.Mail.MailAddress.TryCreate(config[key], out var address) || address.Address != config[key] ||
                    (!builder.Environment.IsDevelopment() && address.Host.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException($"Provide an operator-owned mailbox for {key}.");
            foreach (var key in new[] { "Email:CloudAppUrl", "Email:PrivacyPolicyUrl", "Email:WindowsAppUrl" })
                if (!Uri.TryCreate(config[key], UriKind.Absolute, out var url) || url.Scheme != "https" ||
                    url.UserInfo.Length != 0 || (!builder.Environment.IsDevelopment() && url.Host.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException($"Provide an operator-owned HTTPS destination for {key}.");
            if (string.Equals(config["Email:Provider"] ?? "Smtp", "Smtp", StringComparison.OrdinalIgnoreCase) && !config.GetValue("Email:Smtp:UseStartTls", true) &&
                !(builder.Environment.IsDevelopment() && config["Email:Smtp:Host"] == "127.0.0.1"))
                throw new InvalidOperationException("Unencrypted SMTP requires a Development capture on loopback.");
        }
        var ai = config.GetValue<bool>("Features:AiEnabled");
        if (ai && string.IsNullOrWhiteSpace(config["OpenAI:ApiKey"]))
            throw new InvalidOperationException("AI requires an operator-provided key.");
        if (config.GetValue<bool>("Mcp:Enabled") && !config.GetValue<bool>("Features:McpEnabled"))
            throw new InvalidOperationException("Enable Features:McpEnabled before enabling MCP.");
        var attachments = config.GetValue("Features:AttachmentsEnabled", true);
        var max = config.GetValue<int>("Limits:MaxWorkspaces");
        // Only SelfHosted has opt-in quotas. The connected profile retains the
        // previous file and installation ceilings in addition to Billing policy.
        var mb = config.GetValue("Limits:MaxAttachmentSizeMB", connected ? 100 : 0);
        var gb = config.GetValue("Limits:StorageQuotaGB", connected ? 25 : 0);
        var installationBytes = config.GetValue("Limits:InstallationAttachmentBytes", connected ? gb * 1_000_000_000L : 0L);
        if (max < 0 || mb < 0 || gb < 0 || installationBytes < 0 ||
            (connected && (mb is 0 or > 1000 || gb == 0 || installationBytes == 0)))
            throw new InvalidOperationException("Invalid self-hosted storage or workspace limits.");
        if (attachments && !(config["Attachments:Provider"] switch
            {
                "LocalFileSystem" or "S3Compatible" => Path.IsPathFullyQualified(config["Attachments:Root"] ?? ""),
                "AzureBlob" => !string.IsNullOrWhiteSpace(config["Attachments:ConnectionString"]) ||
                    config.GetValue<bool>("Attachments:UseManagedIdentity") && !string.IsNullOrWhiteSpace(config["Attachments:AccountUrl"]),
                _ => false
            }))
            throw new InvalidOperationException("Set up persistent storage or disable attachments.");
        if (!attachments)
            builder.Services.PostConfigure<KanbanTasker.Application.Feedback.FeedbackOptions>(o => o.Screenshots.Enabled = false);
        if (connected)
        {
            var policy = new IndependentAttachmentPolicy(
                attachments, config["Limits:StorageQuotaGB"] is null ? null : gb * 1_000_000_000L);
            builder.Services.PostConfigure<BillingOptions>(o => o.IndependentAttachments = policy);
        }
        var provider = config["Attachments:Provider"];
        builder.Services.PostConfigure<AttachmentOptions>(o =>
        {
            o.ApplyIndependentLimits(mb * 1_000_000L, gb * 1_000_000_000L, installationBytes);
            if (provider is "LocalFileSystem" or "S3Compatible")
                o.SingleUploadThresholdBytes = o.MaxFileSizeBytes; // The API proxy accepts a single streamed PUT.
            else if (provider == "AzureBlob")
                AzureBlobAttachmentStorage.ApplyTransferLimits(o);
        });
        return new CommunityFeatures(ai, attachments, max, gb * 1_000_000_000L, mb * 1_000_000L);
    }
}
