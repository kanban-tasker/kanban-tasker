using KanbanTasker.WinUI.Services.Billing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class BillingReturnUrlsTests
{
    [Theory]
    [InlineData("CheckoutSuccessUrl", "?checkout=success&provider=stripe&session_id={CHECKOUT_SESSION_ID}")]
    [InlineData("CheckoutCancelUrl", "?checkout=cancel")]
    [InlineData("PortalReturnUrl", "")]
    [InlineData("PortalReturnUrl", "?billing_portal=return")]
    public void OnlyWebModeUsesTheConfiguredSiteAndExplicitUrlsWin(string key, string query)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        const string protocol = "example://billing/return";
        string Resolve() => BillingReturnUrls.Resolve(config, "https://boards.example.invalid/", key, protocol, query);

        Assert.Equal(protocol, Resolve());
        config["Billing:" + key] = "example://custom";
        Assert.Equal("example://custom", Resolve());
        config["Billing:CheckoutReturnMode"] = "web";
        Assert.Equal("https://boards.example.invalid/account" + query, Resolve());
        config["Billing:Fallback" + key] = "https://web.example.invalid/explicit" + query;
        Assert.Equal("https://web.example.invalid/explicit" + query, Resolve());
        config["Billing:CheckoutReturnMode"] = "WinUiProtocol";
        Assert.Equal("example://custom", Resolve());
    }
}
