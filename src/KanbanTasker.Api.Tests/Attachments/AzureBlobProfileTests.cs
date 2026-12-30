using KanbanTasker.Api.Attachments;
using KanbanTasker.Api.Billing;
using KanbanTasker.Api.Hosting;
using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Billing;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Tests.Attachments;

public sealed class AzureBlobProfileTests
{
    [Fact]
    public void ManagedKeepsAzureDefaultsAndDoesNotApplyIndependentStorageCaps()
    {
        var builder = CreateBuilder("Managed");
        builder.Configuration["Attachments:UseManagedIdentity"] = "true";
        builder.Configuration["Attachments:AccountUrl"] = "https://storage.example.invalid";
        builder.Configuration["Attachments:MaxFileSizeBytes"] = "1234567";
        builder.Configuration["Limits:MaxAttachmentSizeMB"] = "1";

        Assert.Null(InstallProfile.Configure(builder));

        using var services = builder.Services.BuildServiceProvider();
        var storage = services.GetRequiredService<IOptions<AttachmentStorageOptions>>();
        Assert.Equal("AzureBlob", storage.Value.Provider);
        Assert.True(storage.Value.UseManagedIdentity);
        Assert.Empty(storage.Value.ConnectionString);
        AssertAzureStorage(storage);
        Assert.Equal(1_234_567L, services.GetRequiredService<IOptions<AttachmentOptions>>().Value.MaxFileSizeBytes);
    }

    [Theory]
    [InlineData("SelfHosted", false)]
    [InlineData("SelfHosted", true)]
    [InlineData("SelfHostedWithBilling", false)]
    [InlineData("SelfHostedWithBilling", true)]
    public void IndependentAzureStorageSupportsBothCredentialFormsAndHonorsOperatorLimits(
        string profile, bool useIdentity)
    {
        var builder = CreateBuilder(profile);
        builder.Configuration["Attachments:Provider"] = "AzureBlob";
        builder.Configuration["Attachments:Container"] = "example-files";
        if (useIdentity)
        {
            builder.Configuration["Attachments:UseManagedIdentity"] = "true";
            builder.Configuration["Attachments:AccountUrl"] = "https://storage.example.invalid";
        }
        else
        {
            builder.Configuration["Attachments:ConnectionString"] = "UseDevelopmentStorage=true";
        }
        builder.Configuration["Limits:MaxAttachmentSizeMB"] = "2";
        builder.Configuration["Limits:InstallationAttachmentBytes"] = "4000000";

        var features = InstallProfile.Configure(builder);
        Assert.NotNull(features);
        Assert.True(features.AttachmentsEnabled);

        using var services = builder.Services.BuildServiceProvider();
        var storage = services.GetRequiredService<IOptions<AttachmentStorageOptions>>();
        Assert.Equal("example-files", storage.Value.Container);
        AssertAzureStorage(storage);
        var limits = services.GetRequiredService<IOptions<AttachmentOptions>>().Value;
        Assert.Equal(2_000_000L, limits.MaxFileSizeBytes);
        Assert.Equal(4_000_000L, limits.InstallationQuotaBytes);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(false, "https://storage.example.invalid")]
    [InlineData(true, null)]
    public void IndependentAzureStorageRejectsMissingAccountOrMissingIdentity(bool useIdentity, string? url)
    {
        var builder = CreateBuilder("SelfHosted");
        builder.Configuration["Attachments:Provider"] = "AzureBlob";
        builder.Configuration["Attachments:UseManagedIdentity"] = useIdentity.ToString();
        builder.Configuration["Attachments:AccountUrl"] = url;

        Assert.Throws<InvalidOperationException>(() => InstallProfile.Configure(builder));

        using var services = builder.Services.BuildServiceProvider();
        var storage = new AzureBlobAttachmentStorage(services.GetRequiredService<IOptions<AttachmentStorageOptions>>());
        Assert.False(storage.IsConfigured);
        Assert.False(storage.CreateExportArtifactStorage().IsConfigured);
    }

    [Theory]
    [InlineData(null, null, null, 0, 0, 0)]
    [InlineData("0", "0", "0", 0, 0, 0)]
    [InlineData("1", null, null, 1_000_000, 0, 0)]
    [InlineData("2048", null, null, 2_048_000_000, 0, 0)]
    [InlineData(null, "2", null, 0, 2_000_000_000, 0)]
    [InlineData(null, null, "50000", 0, 0, 50_000)]
    [InlineData("100", "25", "100000000000", 100_000_000, 25_000_000_000, 100_000_000_000)]
    public async Task SelfHostedAttachmentLimitsAreIndependent(
        string? file, string? account, string? installation, long fileBytes, long accountBytes, long installationBytes)
    {
        var builder = CreateStorageBuilder("SelfHosted");
        if (file != null) builder.Configuration["Limits:MaxAttachmentSizeMB"] = file;
        if (account != null) builder.Configuration["Limits:StorageQuotaGB"] = account;
        if (installation != null) builder.Configuration["Limits:InstallationAttachmentBytes"] = installation;

        var features = InstallProfile.Configure(builder);
        using var services = builder.Services.BuildServiceProvider();
        var options = services.GetRequiredService<IOptions<AttachmentOptions>>().Value;
        var gateway = new NullBillingGateway(features);
        var policy = await new BillingFeatureGate(gateway).GetAttachmentStoragePolicyAsync("local");
        var access = await gateway.GetEntitlementsAsync("local");

        Assert.False(policy.BillingEnabled);
        Assert.True(policy.AttachmentsEnabled);
        Assert.Equal(fileBytes, access.GetLong("attachments.max_file_size_bytes"));
        Assert.Equal(accountBytes == 0 ? (long?)null : accountBytes, policy.StorageLimitBytes);
        Assert.Equal(accountBytes, AttachmentStorageLimits.EffectiveLimit(policy, options));
        Assert.Equal(accountBytes, options.AccountQuotaBytes);
        Assert.Equal(installationBytes, options.InstallationQuotaBytes);
        Assert.Equal(fileBytes == 0 ? 50_000L * 8 * 1024 * 1024 : fileBytes, options.MaxFileSizeBytes);
        // Azure still uses block uploads above its configured threshold.
        Assert.Equal(16 * 1024 * 1024, options.SingleUploadThresholdBytes);
    }

    [Theory]
    [InlineData("Managed", true, null)]
    [InlineData("SelfHosted", true, null)]
    [InlineData("SelfHostedWithBilling", false, null)]
    [InlineData("SelfHostedWithBilling", true, null)]
    [InlineData("SelfHostedWithBilling", true, "3")]
    public void OnlyConnectedSelfHostingAppliesAnOperatorPolicyToTheCatalog(string profile, bool enabled, string? gb)
    {
        var builder = CreateStorageBuilder(profile);
        builder.Configuration["Features:AttachmentsEnabled"] = enabled.ToString();
        if (gb != null) builder.Configuration["Limits:StorageQuotaGB"] = gb;
        InstallProfile.Configure(builder);
        using var services = builder.Services.BuildServiceProvider();
        var policy = services.GetRequiredService<IOptions<BillingOptions>>().Value.IndependentAttachments;
        if (profile != "SelfHostedWithBilling")
        {
            Assert.Null(policy);
            return;
        }
        Assert.NotNull(policy);
        Assert.Equal(enabled, policy.Enabled);
        Assert.Equal(gb is null ? (long?)null : 3_000_000_000L, policy.AccountCeilingBytes);
    }

    [Theory]
    [InlineData("SelfHosted")]
    [InlineData("SelfHostedWithBilling")]
    public void BothIndependentProfilesRespectAzureBlockLimits(string profile)
    {
        var builder = CreateStorageBuilder(profile);
        builder.Configuration["Attachments:BlockUploadBlockSizeBytes"] = "1024";
        InstallProfile.Configure(builder);
        using var services = builder.Services.BuildServiceProvider();
        var options = services.GetRequiredService<IOptions<AttachmentOptions>>().Value;
        Assert.Equal(51_200_000L, options.MaxFileSizeBytes);
    }

    [Fact]
    public void PrivateTransfersKeepFeedbackSeparateFromTaskLimits()
    {
        var tasks = new AttachmentOptions { MaxFileSizeBytes = 1_000_000 };
        var feedback = new KanbanTasker.Application.Feedback.FeedbackOptions();
        Assert.Equal(5_242_880L, PrivateTransfers.UploadLimit("feedback/12/34/ab", tasks, feedback));
        Assert.Equal(1_000_000L, PrivateTransfers.UploadLimit("tasks/feedback/ab", tasks, feedback));
        tasks.MaxFileSizeBytes = AttachmentStorageLimits.MaxTransferBytes;
        feedback.Screenshots.MaxImageSizeBytes = 512;
        Assert.Equal(512L, PrivateTransfers.UploadLimit("feedback/12/34/ab", tasks, feedback));
    }

    [Theory]
    [InlineData("Managed", 157_286_400, 2_147_483_648, 0)]
    [InlineData("SelfHostedWithBilling", 100_000_000, 25_000_000_000, 25_000_000_000)]
    public void BillingProfilesRetainDefaultFileAndStorageLimits(
        string profile, long file, long account, long installation)
    {
        var builder = CreateStorageBuilder(profile);
        InstallProfile.Configure(builder);
        using var services = builder.Services.BuildServiceProvider();
        var options = services.GetRequiredService<IOptions<AttachmentOptions>>().Value;
        Assert.Equal(file, options.MaxFileSizeBytes);
        Assert.Equal(account, options.AccountQuotaBytes);
        Assert.Equal(installation, options.InstallationQuotaBytes);
        Assert.False(options.UncappedAccount);
        Assert.Equal(0, AttachmentStorageLimits.EffectiveLimit(new(false, 0, true), options));
        Assert.Equal(12345, AttachmentStorageLimits.EffectiveLimit(new(true, 12345, true), options));
        Assert.Equal(account, AttachmentStorageLimits.EffectiveLimit(new(true, null, true), options));
    }

    [Theory]
    [InlineData("SelfHosted", "MaxAttachmentSizeMB", "-1")]
    [InlineData("SelfHosted", "StorageQuotaGB", "-1")]
    [InlineData("SelfHosted", "InstallationAttachmentBytes", "-1")]
    [InlineData("SelfHostedWithBilling", "MaxAttachmentSizeMB", "0")]
    [InlineData("SelfHostedWithBilling", "MaxAttachmentSizeMB", "1001")]
    [InlineData("SelfHostedWithBilling", "StorageQuotaGB", "0")]
    [InlineData("SelfHostedWithBilling", "InstallationAttachmentBytes", "0")]
    public void InvalidLimitsFailAtStartup(string profile, string setting, string value)
    {
        var builder = CreateStorageBuilder(profile);
        builder.Configuration["Limits:" + setting] = value;
        Assert.Throws<InvalidOperationException>(() => InstallProfile.Configure(builder));
    }

    [Theory]
    [InlineData("LocalFileSystem", "SelfHosted", 9_007_199_254_740_991L)]
    [InlineData("S3Compatible", "SelfHosted", 9_007_199_254_740_991L)]
    [InlineData("LocalFileSystem", "SelfHostedWithBilling", 100_000_000)]
    [InlineData("S3Compatible", "SelfHostedWithBilling", 100_000_000)]
    public void ProxyProvidersKeepStreamingLargeFilesInOnePut(string provider, string profile, long maxBytes)
    {
        var builder = CreateBuilder(profile);
        builder.Configuration["Attachments:Provider"] = provider;
        builder.Configuration["Attachments:Root"] = Path.GetTempPath();
        InstallProfile.Configure(builder);
        using var services = builder.Services.BuildServiceProvider();
        var options = services.GetRequiredService<IOptions<AttachmentOptions>>().Value;
        Assert.Equal(maxBytes, options.MaxFileSizeBytes);
        Assert.Equal(maxBytes, options.SingleUploadThresholdBytes);
    }

    [Fact]
    public void AzureTransferLimitPreservesConfiguredBlockMemoryAndCannotOverflow()
    {
        var options = new AttachmentOptions { SingleUploadThresholdBytes = long.MaxValue, BlockUploadBlockSizeBytes = int.MaxValue };
        options.ApplyIndependentLimits(0, 0, 0);
        AzureBlobAttachmentStorage.ApplyTransferLimits(options);
        Assert.Equal(50_000L * int.MaxValue, options.MaxFileSizeBytes);
        Assert.Equal(int.MaxValue, options.BlockUploadBlockSizeBytes);
        Assert.Equal(5_000L * 1024 * 1024, options.SingleUploadThresholdBytes);
    }

    private static WebApplicationBuilder CreateStorageBuilder(string profile)
    {
        var builder = CreateBuilder(profile);
        builder.Configuration["Attachments:Provider"] = "AzureBlob";
        builder.Configuration["Attachments:ConnectionString"] = "UseDevelopmentStorage=true";
        return builder;
    }

    private static void AssertAzureStorage(IOptions<AttachmentStorageOptions> options)
    {
        // Validate local configuration only. No token acquisition, I/O or Azure account is needed.
        var storage = new AzureBlobAttachmentStorage(options);
        Assert.True(storage.IsConfigured);
        var exports = Assert.IsType<AzureAppendWorkspaceExportArtifactStorage>(storage.CreateExportArtifactStorage());
        Assert.True(exports.IsConfigured);
    }

    private static WebApplicationBuilder CreateBuilder(string profile)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection();
        builder.Configuration["Installation:Profile"] = profile;
        builder.Configuration["Billing:Enabled"] = (profile != "SelfHosted").ToString();
        builder.Configuration["Billing:BaseUrl"] = "https://billing.example.invalid";
        builder.Configuration["Billing:ClientId"] = "test";
        builder.Configuration["Billing:ClientSecret"] = Guid.NewGuid().ToString("N");
        builder.Configuration["Authentication:EnvironmentAccess:Mode"] = "EmailAllowlist";
        builder.Configuration["Authentication:KanbanTokens:SigningKey"] = Guid.NewGuid().ToString("N");
        builder.Configuration["Authentication:BrowserSessions:CsrfSigningKey"] = Guid.NewGuid().ToString("N");
        var section = builder.Configuration.GetSection("Attachments");
        builder.Services.Configure<AttachmentStorageOptions>(section);
        builder.Services.Configure<AttachmentOptions>(section);
        return builder;
    }
}
