using KanbanTasker.Api.Ai.Region;
using KanbanTasker.Api.Hosting;
using KanbanTasker.Application.Ai.Region;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Tests;

public sealed class AiRegionRegistrationTests
{
    [Theory]
    [InlineData("SelfHosted")]
    [InlineData("SelfHostedWithBilling")]
    [InlineData("Managed")]
    public void Default_requires_verified_ingress_and_country_database(string profile)
    {
        var builder = Installation(profile);
        builder.Services.AddAiRegion(builder.Configuration, InstallProfile.Configure(builder));
        using var provider = builder.Services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;

        Assert.IsType<HttpAiRegionContext>(services.GetRequiredService<IAiRegionContext>());
        Assert.Contains(services.GetServices<IHostedService>(), service => service is CountryDatabaseSyncService);
        var policy = services.GetRequiredService<IAiRegionalPolicy>();
        Assert.Equal(AiAvailabilityDto.Unavailable, policy.GetAvailability().Reason);
        Assert.Throws<AiRegionDeniedException>(policy.EnsureNewWorkAllowed);
    }

    [Fact]
    public void Single_country_uses_the_reviewed_policy_without_any_database_or_request_input()
    {
        var builder = Installation("SelfHosted");
        builder.Configuration["AiRegion:Mode"] = "SingleCountry";
        builder.Configuration["AiRegion:CountryCode"] = "GB";
        builder.Services.AddAiRegion(builder.Configuration, InstallProfile.Configure(builder));
        using var provider = builder.Services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;

        Assert.Null(services.GetService<MaxMindCountryDatabase>());
        Assert.Equal("SingleCountry", services.GetRequiredService<IOptions<AiRegionOptions>>().Value.Mode);
        Assert.DoesNotContain(services.GetServices<IHostedService>(),
            service => service is CountryDatabaseSyncService or MaxMindCountryDatabase);
        var request = new DefaultHttpContext();
        request.Request.Headers["X-Country-Code"] = "ZZ";
        request.Request.Headers["X-Forwarded-For"] = "127.0.0.1";
        services.GetRequiredService<IHttpContextAccessor>().HttpContext = request;
        Assert.Equal(new AiRegionLocation("GB", true), services.GetRequiredService<IAiRegionContext>().Resolve());
        var policy = services.GetRequiredService<IAiRegionalPolicy>();
        Assert.Equal(new AiAvailabilityDto(true, null, AiRegionalPolicy.Version), policy.GetAvailability());
        policy.EnsureNewWorkAllowed();
    }

    [Theory]
    [InlineData("SelfHosted")]
    [InlineData("SelfHostedWithBilling")]
    public void Disabled_delegates_location_to_operator_without_a_country_or_geoip(string profile)
    {
        var builder = Installation(profile);
        builder.Configuration["AiRegion:Mode"] = "Disabled";
        builder.Services.AddAiRegion(builder.Configuration, InstallProfile.Configure(builder));
        using var provider = builder.Services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        Assert.Null(services.GetService<IAiRegionContext>());
        Assert.Null(services.GetService<MaxMindCountryDatabase>());
        Assert.DoesNotContain(services.GetServices<IHostedService>(),
            service => service is CountryDatabaseSyncService or MaxMindCountryDatabase);
        var policy = Assert.Single(services.GetServices<IAiRegionalPolicy>());
        Assert.Equal(new AiAvailabilityDto(true, null, "operator-managed-v1"), policy.GetAvailability());
        policy.EnsureNewWorkAllowed();
    }

    [Theory]
    [InlineData("Managed", true)]
    [InlineData("Managed", false)]
    [InlineData("SelfHosted", false)]
    [InlineData("SelfHostedWithBilling", false)]
    public void Disabled_cannot_enable_ai_or_change_managed_location_checks(string profile, bool enabled)
    {
        var builder = Installation(profile);
        builder.Configuration["Features:AiEnabled"] = enabled.ToString();
        builder.Configuration["AiRegion:Mode"] = "Disabled";
        var features = InstallProfile.Configure(builder);
        Assert.Throws<InvalidOperationException>(() => builder.Services.AddAiRegion(builder.Configuration, features));
        Assert.DoesNotContain(builder.Services, descriptor => descriptor.ServiceType == typeof(IAiRegionalPolicy));
    }

    [Theory]
    [InlineData("SelfHosted", "SingleCountry")]
    [InlineData("SelfHosted", "Disabled")]
    [InlineData("SelfHostedWithBilling", "Disabled")]
    public void Operator_still_requires_a_key(string profile, string mode)
    {
        var builder = Installation(profile);
        builder.Configuration["AiRegion:Mode"] = mode;
        if (mode == "SingleCountry") builder.Configuration["AiRegion:CountryCode"] = "GB";
        builder.Configuration["OpenAI:ApiKey"] = "";
        var error = Assert.Throws<InvalidOperationException>(() => InstallProfile.Configure(builder));
        Assert.Contains("operator-provided key", error.Message);
    }

    [Theory]
    [InlineData("Managed", true)]
    [InlineData("SelfHostedWithBilling", true)]
    [InlineData("SelfHosted", false)]
    public void Single_country_is_only_for_operator_funded_kora(string profile, bool enabled)
    {
        var builder = Installation(profile);
        builder.Configuration["Features:AiEnabled"] = enabled.ToString();
        builder.Configuration["AiRegion:Mode"] = "SingleCountry";
        builder.Configuration["AiRegion:CountryCode"] = "US";
        var features = InstallProfile.Configure(builder);
        Assert.Throws<InvalidOperationException>(() => builder.Services.AddAiRegion(builder.Configuration, features));
    }

    [Theory]
    [InlineData(null, "US")]
    [InlineData("GeoIP", "US")]
    [InlineData("Disabled", "US")]
    [InlineData("disabled", null)]
    [InlineData("Off", null)]
    [InlineData("SingleCountry", null)]
    [InlineData("SingleCountry", "")]
    [InlineData("SingleCountry", "us")]
    [InlineData("SingleCountry", "USA")]
    [InlineData("SingleCountry", "GB ")]
    [InlineData("SingleCountry", "ZZ")]
    [InlineData("SingleCountry", "CN")]
    [InlineData("SingleCountry", "UA")]
    public void Unknown_missing_or_unsupported_settings_reject_startup(string? mode, string? country)
    {
        var builder = Installation("SelfHosted");
        if (mode is not null) builder.Configuration["AiRegion:Mode"] = mode;
        if (country is not null) builder.Configuration["AiRegion:CountryCode"] = country;
        var features = InstallProfile.Configure(builder);
        Assert.Throws<InvalidOperationException>(() => builder.Services.AddAiRegion(builder.Configuration, features));
    }

    [Theory]
    [InlineData("IngressVerified", "true")]
    [InlineData("StorageBlobUri", "https://storage.example.invalid/country.mmdb")]
    [InlineData("DatabasePath", "country.mmdb")]
    [InlineData("MaximumDatabaseAgeDays", "5")]
    public void Non_geoip_modes_reject_mixed_database_configuration(string setting, string value)
    {
        foreach (var mode in new[] { "SingleCountry", "Disabled" })
        {
            var builder = Installation("SelfHosted");
            builder.Configuration["AiRegion:Mode"] = mode;
            if (mode == "SingleCountry") builder.Configuration["AiRegion:CountryCode"] = "US";
            builder.Configuration[$"AiRegion:{setting}"] = value;
            var features = InstallProfile.Configure(builder);
            Assert.Throws<InvalidOperationException>(() => builder.Services.AddAiRegion(builder.Configuration, features));
        }
    }

    private static WebApplicationBuilder Installation(string profile)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton(TimeProvider.System);
        var config = builder.Configuration;
        config["Installation:Profile"] = profile;
        config["Billing:Enabled"] = (profile != "SelfHosted").ToString();
        config["Billing:BaseUrl"] = "https://billing.example.invalid";
        config["Billing:ClientId"] = "test";
        config["Billing:ClientSecret"] = "test";
        config["Authentication:EnvironmentAccess:Mode"] = "EmailAllowlist";
        config["Authentication:KanbanTokens:SigningKey"] = new string('a', 32);
        config["Authentication:BrowserSessions:CsrfSigningKey"] = new string('b', 32);
        config["Features:AttachmentsEnabled"] = "false";
        config["Features:AiEnabled"] = "true";
        config["OpenAI:ApiKey"] = "test";
        return builder;
    }
}
