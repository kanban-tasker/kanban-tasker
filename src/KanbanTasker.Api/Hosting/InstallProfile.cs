using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Billing;

namespace KanbanTasker.Api.Hosting;

public static class InstallProfile
{
    public static CommunityFeatures? Configure(WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        if (builder.Environment.IsDevelopment())
        {
            config.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false)
                .AddUserSecrets<Program>(optional: true, reloadOnChange: false)
                .AddEnvironmentVariables();
        }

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
        var mb = config.GetValue("Limits:MaxAttachmentSizeMB", 100);
        var gb = config.GetValue("Limits:StorageQuotaGB", 25);
        var installationBytes = config.GetValue("Limits:InstallationAttachmentBytes", gb * 1_000_000_000L);
        if (max < 0 || mb is < 1 or > 1000 || gb < 1 || installationBytes < 1)
            throw new InvalidOperationException("Invalid community storage or workspace limits.");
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
        builder.Services.PostConfigure<AttachmentOptions>(o =>
        {
            o.MaxFileSizeBytes = mb * 1_000_000L;
            o.AccountQuotaBytes = gb * 1_000_000_000L;
            o.InstallationQuotaBytes = installationBytes;
        });
        return new CommunityFeatures(ai, attachments, max, gb * 1_000_000_000L);
    }
}
