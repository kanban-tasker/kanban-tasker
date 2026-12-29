using KanbanTasker.Api.Attachments;
using KanbanTasker.Api.Hosting;
using KanbanTasker.Application.Attachments;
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
