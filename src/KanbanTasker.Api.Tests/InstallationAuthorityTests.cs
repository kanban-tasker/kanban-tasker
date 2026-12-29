using KanbanTasker.Api.Billing;
using KanbanTasker.Api.Notifications;
using KanbanTasker.Application.Notifications;
using KanbanTasker.Application.Billing;

namespace KanbanTasker.Api.Tests;

public sealed class InstallationAuthorityTests
{
    [Theory]
    [InlineData("https://billing.example.invalid", null, true)]
    [InlineData("https://billing.example.invalid", "https://billing.example.invalid/oauth/token", true)]
    [InlineData("https://billing.example.invalid", "https://other.example.invalid/oauth/token", false)]
    [InlineData("https://billing.example.invalid/path", null, false)]
    [InlineData("https://billing.example.invalid.other.invalid", null, false)]
    [InlineData("https://person@billing.example.invalid", null, false)]
    [InlineData("http://127.0.0.1", null, false)]
    public void ManagedCredentialsRequireThePinnedOrigin(string address, string? token, bool accepted)
    {
        var options = new BillingOptions { Enabled = true, BaseUrl = address, TokenUrl = token };
        Assert.False(BillingEnvironmentPolicy.IsAllowed("Production", options));
        Assert.Equal(accepted, BillingEnvironmentPolicy.IsAllowed("Production", options, "https://billing.example.invalid"));
    }

    [Fact]
    public void CallbackAndPushIdentityMustMatchEnvironment()
    {
        var callback = new BillingCheckoutReturnOptions { ProtocolScheme = "boards-example" };
        Assert.True(BillingCheckoutReturnEnvironmentPolicy.IsAllowed("Production", callback, "boards-example"));
        Assert.False(BillingCheckoutReturnEnvironmentPolicy.IsAllowed("Production", callback, "boards-example-stage"));
        callback.ProtocolScheme = "javascript";
        Assert.False(BillingCheckoutReturnEnvironmentPolicy.IsAllowed("Production", callback, "javascript"));
        var fcm = new FcmOptions { Enabled = true, ProjectId = "sample", Environment = "development" };
        var auth = new FcmAuthenticationOptions { Mode = FcmAuthenticationOptions.ApplicationDefaultMode };
        Assert.True(FcmEnvironmentPolicy.IsAllowed("Development", fcm, auth, "sample"));
        Assert.False(FcmEnvironmentPolicy.IsAllowed("Development", fcm, auth, "other"));
        Assert.False(FcmEnvironmentPolicy.IsAllowed("Production", fcm, auth, "sample"));
    }

    [Fact]
    public async Task NoBillingAllowsAdditionalWorkspacesAndConfiguredFeaturesWithoutCommerce()
    {
        var gateway = new NullBillingGateway(new(true, true, 0, 1000000));
        var gate = new BillingFeatureGate(gateway);
        await gate.EnsureWorkspaceCreationAllowedAsync("owner", 100);
        await gate.EnsureAiAssistantAllowedAsync("owner");
        Assert.True((await gate.GetAttachmentStoragePolicyAsync("owner")).AttachmentsEnabled);
        Assert.Equal("disabled", (await gateway.GetStatusAsync("owner")).SubscriptionStatus);
        Assert.Empty(await gateway.GetPlansAsync());
    }
}
