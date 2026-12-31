using KanbanTasker.Api.Hosting;
using KanbanTasker.Application.Feedback;
using KanbanTasker.DataAccess.Entities;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Tests;

public sealed class IndependentFeedbackRoutingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SupportMailboxIsSeparateFromFeedbackRecipient(bool withBilling)
    {
        var builder = CreateBuilder(withBilling);
        builder.Services.Configure<FeedbackOptions>(builder.Configuration.GetSection("Feedback"));

        Assert.NotNull(InstallProfile.Configure(builder));

        using var services = builder.Services.BuildServiceProvider();
        var options = services.GetRequiredService<IOptions<FeedbackOptions>>().Value;
        var report = new UserFeedbackEntity { Id = 25, ContactEmail = "author@example.org", CanContact = false };
        var message = FeedbackSupportEmailRequestFactory.Create(report, options.SupportEmail);
        Assert.Equal("triage@example.org", message.RecipientEmail);
        Assert.NotEqual(builder.Configuration["Email:SupportEmail"], message.RecipientEmail);
        Assert.Equal("no", message.TemplateData!["canContact"]);
        Assert.False(options.Screenshots.Enabled);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(false, "")]
    [InlineData(false, "broken")]
    [InlineData(true, "   ")]
    [InlineData(true, "triage@example.invalid")]
    [InlineData(true, "first@example.org,second@example.org")]
    public void EnabledMailRequiresOneExplicitFeedbackRecipient(bool withBilling, string? recipient)
    {
        var builder = CreateBuilder(withBilling);
        builder.Configuration["Feedback:SupportEmail"] = recipient;

        var error = Assert.Throws<InvalidOperationException>(() => InstallProfile.Configure(builder));

        Assert.Contains("Feedback:SupportEmail", error.Message);
    }

    [Fact]
    public void DisabledMailNeedsNoFeedbackMailbox()
    {
        var builder = CreateBuilder(false);
        builder.Configuration["Email:Enabled"] = "false";
        builder.Configuration["Feedback:SupportEmail"] = null;
        Assert.NotNull(InstallProfile.Configure(builder));
    }

    [Fact]
    public void NonDevelopmentRequiresTlsEvenWithALoopbackSmtpServer()
    {
        var builder = CreateBuilder(false);
        builder.Configuration["Email:Smtp:Host"] = "127.0.0.1";
        builder.Configuration["Email:Smtp:UseStartTls"] = "false";
        var error = Assert.Throws<InvalidOperationException>(() => InstallProfile.Configure(builder));
        Assert.Contains("SMTP", error.Message);
    }

    private static WebApplicationBuilder CreateBuilder(bool withBilling)
    {
        // Use an isolated configuration without loading a workstation's Development overrides.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        var config = builder.Configuration;
        config["Installation:Profile"] = withBilling ? "SelfHostedWithBilling" : "SelfHosted";
        config["Billing:Enabled"] = withBilling.ToString();
        config["Billing:BaseUrl"] = "https://billing.example.invalid";
        config["Billing:ClientId"] = "test";
        config["Billing:ClientSecret"] = Guid.NewGuid().ToString("N");
        config["Features:AttachmentsEnabled"] = "false";
        config["Authentication:EnvironmentAccess:Mode"] = "EmailAllowlist";
        config["Authentication:KanbanTokens:SigningKey"] = Guid.NewGuid().ToString("N");
        config["Authentication:BrowserSessions:CsrfSigningKey"] = Guid.NewGuid().ToString("N");
        config["Email:Enabled"] = "true";
        config["Email:FromAddress"] = "sender@example.org";
        config["Email:ReplyToAddress"] = "reply@example.org";
        config["Email:SupportEmail"] = "help@example.org";
        config["Feedback:SupportEmail"] = "triage@example.org";
        config["Email:CloudAppUrl"] = "https://example.org/cloud";
        config["Email:PrivacyPolicyUrl"] = "https://example.org/privacy";
        config["Email:WindowsAppUrl"] = "https://example.org/windows";
        return builder;
    }
}
