using System.Net;
using KanbanTasker.Api.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace KanbanTasker.Api.Tests;

public sealed class IndependentHostingTests
{
    [Theory]
    [InlineData("SelfHosted", false)]
    [InlineData("SelfHostedWithBilling", true)]
    public void IndependentHostAcceptsPrivateAzureBlobConfiguration(string profile, bool connected)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        var config = builder.Configuration;
        config["Installation:Profile"] = profile;
        config["Billing:Enabled"] = connected.ToString();
        if (connected)
        {
            config["Billing:BaseUrl"] = "https://billing.example.invalid";
            config["Billing:ClientId"] = "example";
            config["Billing:ClientSecret"] = Guid.NewGuid().ToString("N");
        }
        config["Authentication:EnvironmentAccess:Mode"] = "EmailAllowlist";
        config["Authentication:EnvironmentAccess:AllowedEmails:0"] = "owner@example.invalid";
        config["Authentication:KanbanTokens:SigningKey"] = Guid.NewGuid().ToString("N");
        config["Authentication:BrowserSessions:CsrfSigningKey"] = Guid.NewGuid().ToString("N");
        config["Attachments:Provider"] = "AzureBlob";
        config["Attachments:UseManagedIdentity"] = "true";
        config["Attachments:AccountUrl"] = "https://storage.example.invalid";

        Assert.NotNull(InstallProfile.Configure(builder));
    }

    [Theory]
    [InlineData(1, null)]
    [InlineData(1, "bad-cidr")]
    [InlineData(0, "192.0.2.10/32")]
    [InlineData(2, "192.0.2.10/32")]
    public void InvalidProxyConfigurationStopsStartup(int hops, string? network)
    {
        var settings = Settings();
        settings["ReverseProxy:ForwardLimit"] = hops.ToString();
        if (network is not null)
            settings["ReverseProxy:KnownNetworks:0"] = network;
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddTrustedForwarding(settings));
    }

    [Theory]
    [InlineData("192.0.2.10", "198.51.100.2", "https", "198.51.100.2", "https")]
    [InlineData("192.0.2.11", "198.51.100.2", "https", "192.0.2.11", "http")]
    [InlineData("127.0.0.1", "198.51.100.2", "https", "127.0.0.1", "http")]
    [InlineData("192.0.2.10", "198.51.100.2", null, "192.0.2.10", "http")]
    [InlineData("192.0.2.10", null, "https", "192.0.2.10", "http")]
    [InlineData("192.0.2.10", "203.0.113.9, 198.51.100.2", "http, https", "198.51.100.2", "https")]
    public async Task OnlyImmediateTrustedProxyCanForwardAddressAndScheme(
        string peer, string? forwardedFor, string? forwardedProto, string expectedClient, string expectedScheme)
    {
        var settings = Settings();
        settings["ReverseProxy:KnownNetworks:0"] = "192.0.2.10/32";
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTrustedForwarding(settings);
        await using var provider = services.BuildServiceProvider();
        var app = new ApplicationBuilder(provider);
        app.UseForwardedHeaders();
        app.Run(_ => Task.CompletedTask);

        var context = new DefaultHttpContext { RequestServices = provider };
        context.Connection.RemoteIpAddress = IPAddress.Parse(peer);
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("api.example.invalid");
        context.Request.Headers["X-Forwarded-Host"] = "other.example.invalid";
        if (forwardedFor is not null)
            context.Request.Headers["X-Forwarded-For"] = forwardedFor;
        if (forwardedProto is not null)
            context.Request.Headers["X-Forwarded-Proto"] = forwardedProto;

        await app.Build()(context);

        Assert.Equal(IPAddress.Parse(expectedClient), context.Connection.RemoteIpAddress);
        Assert.Equal(expectedScheme, context.Request.Scheme);
        Assert.Equal("api.example.invalid", context.Request.Host.Value);
    }

    private static IConfigurationRoot Settings() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ReverseProxy:Enabled"] = "true"
        }).Build();
}
