using System.Net;
using System.Security.Claims;
using KanbanTasker.Api.Controllers;
using KanbanTasker.Api.Hosting;
using KanbanTasker.Api.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Tests;

public sealed class StoreReadLimitTests
{
    private const string Apple = "/api/v1/billing/apple/transactions/resolve";
    private const string Play = "/api/v1/billing/google-play/catalog";

    [Fact]
    public void InheritedLimitsPreserveThePersistedAdmissionIdentity()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var profile = RuntimeProfileResolver.Resolve(config);
        // Measured on 0c735b6 before store separation. Changing this value requires an
        // explicit transition for existing databases, even after every host has stopped.
        const string previous = "06972aee3a9b5f074b27283152d9b50d46782ecf027f6cf136f822946bb19f6d";
        Assert.Equal(previous, RuntimeAdmissionIdentityFactory.Create(config, profile, "Testing").ConfigurationHash);
        config["RateLimits:BillingAppleResolution:PermitLimit"] = "6";
        Assert.NotEqual(previous, RuntimeAdmissionIdentityFactory.Create(config, profile, "Testing").ConfigurationHash);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("42")]
    public void MatchingLimitsKeepTheExistingRuleButUseIndependentCounters(string? user)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        if (user is not null)
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("kt_uid", user)], "Test"));

        var options = new ApiRateLimitOptions();
        options.BillingCatalog.PermitLimit = 4;
        options.BillingCatalog.WindowSeconds = 90;
        options.BillingAppleResolution.PermitLimit = 4;
        var policies = new RequestRateLimitPolicies(Options.Create(options));
        var play = policies.Endpoint(context, ApiRateLimitPolicies.BillingCatalog);
        var apple = policies.Endpoint(context, ApiRateLimitPolicies.BillingAppleResolution);
        Assert.Equal(play.Rule, apple.Rule);
        Assert.Equal(new RateLimitRule("billing-catalog", 4, TimeSpan.FromSeconds(90)), play.Rule);
        Assert.Single(policies.Rules, r => r.Name == play.Rule.Name);
        Assert.DoesNotContain(policies.Rules, r => r.Name == ApiRateLimitPolicies.BillingAppleResolution);
        Assert.Equal(policies.Global(context).CallerDigest, play.CallerDigest);
        Assert.NotEqual(play.CallerDigest, apple.CallerDigest);
        var otherHost = new RequestRateLimitPolicies(Options.Create(options));
        Assert.Equal(apple, otherHost.Endpoint(context, ApiRateLimitPolicies.BillingAppleResolution));
    }

    [Theory]
    [InlineData(Apple, Play)]
    [InlineData(Play, Apple)]
    public async Task ExhaustingOneStoreDoesNotConsumeTheOtherStoresPermits(string first, string second)
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        for (var i = 0; i < 10; i++)
            await ExpectAsync(client, first);
        await ExpectAsync(client, first, HttpStatusCode.TooManyRequests);
        for (var i = 0; i < 10; i++)
            await ExpectAsync(client, second);
        await ExpectAsync(client, second, HttpStatusCode.TooManyRequests);
        await ExpectAsync(client, first, HttpStatusCode.TooManyRequests);
        await ExpectAsync(client, first, account: "2");
        await ExpectAsync(client, second, account: "2");
        await ExpectAsync(client, "/api/v1/billing/overview");
    }

    [Fact]
    public async Task LegacySettingsStillRestrictBothStoresIndependently()
    {
        await using var app = await StartAsync(catalog: 1);
        using var client = app.GetTestClient();
        await ExpectAsync(client, Apple);
        await ExpectAsync(client, Play);
        await ExpectAsync(client, Apple, HttpStatusCode.TooManyRequests);
        await ExpectAsync(client, Play, HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task AppleOverrideKeepsTheCatalogWindowAndDoesNotChangePlay()
    {
        await using var app = await StartAsync(catalog: 2, apple: 1, window: 90);
        using var client = app.GetTestClient();
        await ExpectAsync(client, Play);
        await ExpectAsync(client, Apple);
        await ExpectAsync(client, Apple, HttpStatusCode.TooManyRequests);
        await ExpectAsync(client, Play);
        await ExpectAsync(client, Play, HttpStatusCode.TooManyRequests);

        var rules = app.Services.GetRequiredService<RequestRateLimitPolicies>().Rules;
        Assert.Contains(new RateLimitRule("billing-catalog", 2, TimeSpan.FromSeconds(90)), rules);
        Assert.Contains(new RateLimitRule("billing-apple-resolution", 1, TimeSpan.FromSeconds(90)), rules);
    }

    [Fact]
    public async Task GlobalLimitStillCountsRejectedStoreRequests()
    {
        await using var app = await StartAsync(catalog: 1, global: 2);
        using var client = app.GetTestClient();
        await ExpectAsync(client, Apple);
        await ExpectAsync(client, Apple, HttpStatusCode.TooManyRequests);
        await ExpectAsync(client, Play, HttpStatusCode.TooManyRequests);
        await ExpectAsync(client, Play, account: "2");
    }

    private static async Task ExpectAsync(HttpClient client, string route,
        HttpStatusCode expected = HttpStatusCode.OK, string account = "1")
    {
        using var request = new HttpRequestMessage(route == Apple ? HttpMethod.Post : HttpMethod.Get, route);
        request.Headers.Add("Test-Account", account);
        using var response = await client.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.TooManyRequests)
        {
            Assert.True(response.Headers.RetryAfter?.Delta > TimeSpan.Zero);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        }
    }

    private static async Task<WebApplication> StartAsync(int? catalog = null, int? global = null,
        int? apple = null, int? window = null)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers().AddApplicationPart(typeof(BillingController).Assembly);
        builder.Services.AddApiVersioning().AddMvc();
        if (catalog.HasValue) builder.Configuration["RateLimits:BillingCatalog:PermitLimit"] = catalog.ToString();
        if (window.HasValue) builder.Configuration["RateLimits:BillingCatalog:WindowSeconds"] = window.ToString();
        if (apple.HasValue) builder.Configuration["RateLimits:BillingAppleResolution:PermitLimit"] = apple.ToString();
        if (global.HasValue) builder.Configuration["RateLimits:AuthenticatedGlobal:PermitLimit"] = global.ToString();
        builder.Services.Configure<ApiRateLimitOptions>(builder.Configuration.GetSection("RateLimits"));
        builder.Services.AddSingleton<RequestRateLimitPolicies>();
        builder.Services.AddSingleton<IRequestRateLimiter, MemoryRequestRateLimiter>();

        var app = builder.Build();
        app.UseRouting();
        app.MapControllers();
        // Use the real MVC routes and limiter, stopping before a provider could be called.
        app.Use(async (context, next) =>
        {
            var account = context.Request.Headers["Test-Account"].Single()!;
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("kt_uid", account)], "Test"));
            await next(context);
        });
        app.UseMiddleware<RequestRateLimitingMiddleware>();
        app.Run(context =>
        {
            var endpoint = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
            Assert.Equal(typeof(BillingController), endpoint?.ControllerTypeInfo.AsType());
            return Task.CompletedTask;
        });
        await app.StartAsync();
        return app;
    }
}
