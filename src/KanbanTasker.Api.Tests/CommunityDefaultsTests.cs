using KanbanTasker.Api.Billing;
using KanbanTasker.Api.Notifications;
using KanbanTasker.Application.Email;
using KanbanTasker.Application.Notifications;

namespace KanbanTasker.Api.Tests;

public sealed class CommunityDefaultsTests
{
    [Fact]
    public void DefaultSettingsDoNotContactAnOperator()
    {
        var billing = new BillingOptions();
        Assert.False(billing.Enabled);
        Assert.Empty(billing.BaseUrl);
        Assert.False(new FcmOptions().Enabled);
        var mail = new EmailOptions();
        Assert.False(mail.Enabled);
        Assert.EndsWith("@example.invalid", mail.SupportEmail);
        Assert.EndsWith(".invalid", new Uri(mail.CloudAppUrl).Host);
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    public void UnapprovedServicesAreRejected(string environment)
    {
        var billing = new BillingOptions { Enabled = true, BaseUrl = "https://untrusted.example/" };
        Assert.False(BillingEnvironmentPolicy.IsAllowed(environment, billing));
        var push = new FcmOptions { Enabled = true, ProjectId = "untrusted", Environment = environment };
        Assert.False(FcmEnvironmentPolicy.IsAllowed(environment, push, new FcmAuthenticationOptions()));
    }

    [Fact]
    [Trait("Installation", "Independent")]
    public void CheckoutReturnUsesASeparateScheme()
    {
        var options = new BillingCheckoutReturnOptions();
        Assert.Equal("kanban-community", options.ProtocolScheme);
        Assert.True(BillingCheckoutReturnEnvironmentPolicy.IsAllowed("Development", options));
        Assert.True(BillingCheckoutReturnEnvironmentPolicy.IsAllowed("Production", options));
        Assert.False(BillingCheckoutReturnEnvironmentPolicy.IsAllowed("Staging", options));
        var link = BillingCheckoutReturnLink.Create(options.ProtocolScheme, true, null, null, "settings");
        Assert.Equal(options.ProtocolScheme, new Uri(link).Scheme);
        Assert.Throws<InvalidOperationException>(() =>
            BillingCheckoutReturnLink.Create("unregistered", true, null, null, "settings"));
    }
}
