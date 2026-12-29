using KanbanTasker.Api.Attachments;
using KanbanTasker.Api.Hosting;
using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Workspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Hosting;

namespace KanbanTasker.Api.Tests;

public sealed class CommunityInstallationTests
{
    [Theory]
    [InlineData("workspace-exports/1/job/artifact.zip", "attachment; filename=\"kanban-workspace.zip\"")]
    [InlineData("workspace-exports/1/job/artifact.txt", "attachment")]
    [InlineData("attachments/1/workspace-exports/sample.zip", "attachment")]
    [InlineData("feedback/1/sample.zip", "attachment")]
    public void OnlyWorkspaceExportsSuggestAFixedZipFilename(string key, string disposition)
    {
        Assert.Equal(disposition, PrivateTransfers.DownloadDisposition(key));
    }

    [Theory]
    [InlineData("Managed", false)]
    [InlineData("SelfHosted", true)]
    [InlineData("SelfHostedWithBilling", false)]
    [InlineData("SelfHostedWithBilling", true)]
    [InlineData("Unknown", false)]
    public void RejectsMissingOrMixedBillingPolicy(string profile, bool enabled)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration["Installation:Profile"] = profile;
        builder.Configuration["Billing:Enabled"] = enabled.ToString();
        Assert.Throws<InvalidOperationException>(() => InstallProfile.Configure(builder));
    }

    [Theory]
    [InlineData("WEBSITE_SITE_NAME", "SelfHosted", false)]
    [InlineData("WEBSITE_INSTANCE_ID", "SelfHosted", false)]
    [InlineData("WEBSITE_SITE_NAME", "SelfHostedWithBilling", true)]
    [InlineData("WEBSITE_INSTANCE_ID", "SelfHostedWithBilling", true)]
    public void AppServiceRequiresManagedHostingButStorageDoesNot(string marker, string profile, bool connected)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        var config = builder.Configuration;
        config["Attachments:Provider"] = "AzureBlob";
        config["Attachments:UseManagedIdentity"] = "true";
        config["Attachments:AccountUrl"] = "https://storage.example.invalid";
        Assert.False(AppServiceDataProtection.HasAppServiceMarker(config));
        config[marker] = "example";
        config["Installation:Profile"] = profile;
        config["Billing:Enabled"] = connected.ToString();
        var rejection = Assert.Throws<InvalidOperationException>(() => InstallProfile.Configure(builder));
        Assert.Contains("Azure App Service", rejection.Message);

        config["Installation:Profile"] = "Managed";
        config["Billing:Enabled"] = "true";
        Assert.Null(InstallProfile.Configure(builder));
        Assert.True(AppServiceDataProtection.IsLinuxAppService(config, isLinux: true));
        Assert.False(AppServiceDataProtection.IsLinuxAppService(config, isLinux: false));
    }

    [Fact]
    public void ManagedRequiresExplicitBillingAndProviderSignIn()
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration["Installation:Profile"] = "Managed";
        Assert.Throws<InvalidOperationException>(() => InstallProfile.Configure(builder));

        builder.Configuration["Billing:Enabled"] = "true";
        Assert.Null(InstallProfile.Configure(builder));

        builder.Configuration["Authentication:AllowLocalDevAuth"] = "true";
        Assert.Throws<InvalidOperationException>(() => InstallProfile.Configure(builder));
    }

    [Fact]
    public async Task CommunityLimitsMatchOverviewAndDenyImportWithoutPaidServices()
    {
        var gateway = new NullBillingGateway(new(false, false, 1, 1_000_000_000));
        var gate = new BillingFeatureGate(gateway);
        await gate.EnsureWorkspaceAccessAllowedAsync("a");
        await gate.EnsureWorkspaceCreationAllowedAsync("a", 0);
        var denied = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() => gate.EnsureWorkspaceCreationAllowedAsync("a", 1));
        Assert.Contains("server", denied.Message);
        Assert.DoesNotContain("plan", denied.Message, StringComparison.OrdinalIgnoreCase);
        var import = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            gate.EnsureWorkspaceImportAllowedAsync("a", 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0));
        Assert.Contains("server", import.Message);
        Assert.DoesNotContain("plan", import.Message, StringComparison.OrdinalIgnoreCase);
        await Assert.ThrowsAsync<BillingFeatureDeniedException>(() => gate.EnsureAiAssistantAllowedAsync("a"));
        await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            gate.EnsureWorkspaceImportAllowedAsync("a", 1,0,0,0,0, 1,0,0,0,0,0));
        await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            gate.EnsureWorkspaceImportAllowedAsync("a", 0,0,0,0,0, 0,0,0,0,0,1));
        Assert.False((await gate.GetAttachmentStoragePolicyAsync("a")).AttachmentsEnabled);
        Assert.Empty(await gateway.GetPlansAsync());
        Assert.False(gateway.IsEnabled);
        var unlimited = new BillingFeatureGate(new NullBillingGateway(new(true, true, 0, 25_000_000_000)));
        await unlimited.EnsureWorkspaceCreationAllowedAsync("a", 5000);
        await unlimited.EnsureAiAssistantAllowedAsync("a");
        Assert.Equal(25_000_000_000, (await unlimited.GetAttachmentStoragePolicyAsync("a")).StorageLimitBytes);
    }

    [Fact]
    public async Task UploadsRejectWrongSizeReplaysAndDeletedObjects()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        var transfer = await store.CreateSizedUploadLinkAsync("../name", 1, "text/plain", DateTimeOffset.UtcNow.AddMinutes(1), default);
        var token = transfer.Uri.Query.Split('=')[1];
        Assert.Null(store.ReadGrant("bad"));
        Assert.Equal(1, store.ReadGrant(token)?.Length);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.CommitAsync("../name", new MemoryStream([1,2]), "text/plain", 1, null, default));
        await store.CommitAsync("../name", new MemoryStream([1]), "text/plain", 1, null, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.WriteAsync("../name", new MemoryStream([2]), "text/plain", default));
        var read = await store.OpenReadAsync("../name", default);
        await using (read.Content) Assert.Equal(1, read.Content.ReadByte());
        await store.DeleteAsync("../name", default);
        await Assert.ThrowsAsync<AttachmentStorageNotFoundException>(() => store.OpenReadAsync("../name", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.WriteAsync("../name", new MemoryStream([3]), "text/plain", default));
    }

    [Fact]
    public async Task ExpiredExportWriterCannotPublishOrResurrectADeletedArchive()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        await store.CreateAsync("zip", default);
        await store.AcquireAsync("zip", "writer", default);
        Assert.Equal(WorkspaceExportArtifactDeleteResult.WriterStillOwnsLease, await store.DeleteWithNewLeaseAsync("zip", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RenewAsync("zip", "other", default));
        fixture.Clock.UtcNow = fixture.Clock.UtcNow.AddMinutes(2);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.WriteAsync("zip", "writer", Stream.Null, default));
        Assert.Equal(WorkspaceExportArtifactDeleteResult.Deleted, await store.DeleteWithNewLeaseAsync("zip", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.CreateAsync("zip", default));
    }

    [Fact]
    public async Task DirectProviderTransfersWorkWithoutOidcSettings()
    {
        using var fixture = new Fixture(direct: true);
        var link = await fixture.Store.CreateSizedUploadLinkAsync("sample", 1, "text/plain", DateTimeOffset.UtcNow.AddMinutes(1), default);
        Assert.Equal("https://direct.example.invalid/transfers", link.Uri.GetLeftPart(UriPartial.Path));
        Assert.NotNull(fixture.Store.ReadGrant(link.Uri.Query.Split('=')[1]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("http://127.0.0.1:8080")]
    [InlineData("http://api.example.invalid")]
    [InlineData("https://api.example.invalid/path")]
    [InlineData("https://user@api.example.invalid")]
    [InlineData("https://api.example.invalid?x")]
    [InlineData("https://api.example.invalid#x")]
    public void DirectTransfersRejectInvalidOriginsAndIgnoreStaleOidcSettings(string? origin)
    {
        var config = WebApplication.CreateBuilder().Configuration;
        config["Authentication:Mode"] = "Providers";
        config["Authentication:Oidc:ApiOrigin"] = "https://old.example.invalid";
        config["Installation:ApiOrigin"] = origin;
        Assert.Throws<InvalidOperationException>(() => new DiskStorage.TransferOrigin(config, false));
        config["Installation:ApiOrigin"] = "http://127.0.0.1:8080";
        Assert.Equal("http://127.0.0.1:8080", new DiskStorage.TransferOrigin(config, true).Value);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
        public Clock Clock { get; } = new();
        public DiskStorage Store { get; }
        public Fixture(bool direct = false)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Configuration["Attachments:Root"] = root.FullName;
            builder.Configuration["Authentication:Mode"] = direct ? "Providers" : "Oidc";
            builder.Configuration["Authentication:Oidc:ApiOrigin"] = direct ? null : "https://api.example.invalid";
            builder.Configuration["Installation:ApiOrigin"] = direct ? "https://direct.example.invalid" : null;
            Store = new(builder.Configuration, new EphemeralDataProtectionProvider(), Clock, builder.Environment,
                new DiskStorage.TransferOrigin(builder.Configuration, false));
        }
        public void Dispose() => root.Delete(true);
    }
}
