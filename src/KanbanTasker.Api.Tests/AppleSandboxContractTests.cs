using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using KanbanTasker.Api.Billing;
using KanbanTasker.Application.Billing;
using KanbanTasker.DataAccess.Repositories.Ef;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Tests;

public sealed class AppleSandboxContractTests
{
    private const string Products = "sandboxSubscriptionProducts";

    [Theory]
    [InlineData("Staging", null, null)]
    [InlineData("Staging", "null", null)]
    [InlineData("Staging", "[]", "[]")]
    [InlineData("staging", """["Example.Monthly","another"]""", """["Example.Monthly","another"]""")]
    [InlineData("Production", """["Example.Monthly"]""", null)]
    [InlineData("Development", "[]", null)]
    public async Task PurchaseContextDistinguishesAbsentFromAnEmptySandboxList(
        string environment, string? supplied, string? expected)
    {
        var body = new Dictionary<string, object>
        {
            ["appAccountToken"] = "fixture",
            ["resolutionVersion"] = 1,
            ["accountScope"] = "2",
            ["recoveryEnvironments"] = new[] { "sandbox" }
        };
        if (supplied != null) body[Products] = JsonSerializer.Deserialize<JsonElement>(supplied);

        var context = await Query(environment, body, gateway => gateway.GetApplePurchaseContextAsync("2"));
        var json = JsonSerializer.SerializeToElement(context, JsonSerializerOptions.Web);
        Assert.Equal("fixture", json.GetProperty("appAccountToken").GetString());
        Assert.Equal("2", json.GetProperty("accountScope").GetString());
        Assert.Equal(1, json.GetProperty("resolutionVersion").GetInt32());
        Assert.Equal("sandbox", json.GetProperty("recoveryEnvironments")[0].GetString());
        Assert.Equal(expected != null, json.TryGetProperty(Products, out var products));
        if (expected != null) Assert.Equal(expected, products.GetRawText());
    }

    [Theory]
    [InlineData("3", 1, "sandbox", "Example.Monthly")]
    [InlineData("2", 2, "sandbox", "Example.Monthly")]
    [InlineData("2", 1, "production", "Example.Monthly")]
    [InlineData("2", 1, "sandbox", " ")]
    [InlineData("2", 1, "sandbox", "Example.Monthly ")]
    public async Task InvalidSandboxHintsCannotFallBackToLegacyCheckout(
        string scope, int version, string environment, string sku)
    {
        var response = new ApplePurchaseContext("fixture")
        {
            AccountScope = scope,
            ResolutionVersion = version,
            RecoveryEnvironments = [environment],
            SandboxSubscriptionProducts = [sku]
        };
        var error = await Assert.ThrowsAsync<BillingGatewayException>(() =>
            Query("Staging", response, gateway => gateway.GetApplePurchaseContextAsync("2")));
        Assert.Equal(HttpStatusCode.BadGateway, error.StatusCode);
        Assert.Equal("billing_invalid_response", error.Code);
    }

    private static readonly AppleTransactionResolution Declined = new(1, "sandbox_test_declined", true,
        "expired", "2", "transaction", "sandbox", "Example.Monthly", "Auto-Renewable Subscription");

    [Fact]
    public async Task OnlyAnExpiredSandboxSubscriptionInStagingCanReceiveATestDecline()
    {
        Assert.Equal(Declined, await Resolve("Staging", Declined));
        await AssertInvalid("Production", Declined);
        await AssertInvalid("Development", Declined);
        await AssertInvalid("", Declined);
        foreach (var invalid in new[]
        {
            Declined with { Environment = "production" },
            Declined with { Version = 2 },
            Declined with { FinishAllowed = false },
            Declined with { SubscriptionState = "active" },
            Declined with { ProductType = "Consumable" },
            Declined with { ProductId = " " },
            Declined with { TransactionId = "" },
            Declined with { AccountScope = "3" }
        })
            await AssertInvalid("Staging", invalid);
    }

    [Fact]
    public async Task ProductionKeepsItsExistingResolutionRules()
    {
        var historical = Declined with { Environment = "production", Disposition = "historical_delivery_acknowledged" };
        Assert.Equal(historical, await Resolve("Production", historical));
        await AssertInvalid("Production", historical with { SubscriptionState = "active" });
        var pending = historical with { Disposition = "expired_delivery_unconfirmed", FinishAllowed = false };
        Assert.Equal(pending, await Resolve("Production", pending));
        await AssertInvalid("Production", pending with { AccountScope = "3" });
    }

    private static async Task AssertInvalid(string environment, AppleTransactionResolution response)
    {
        var error = await Assert.ThrowsAsync<BillingGatewayException>(() => Resolve(environment, response));
        Assert.Equal(HttpStatusCode.BadGateway, error.StatusCode);
        Assert.Equal("billing_invalid_response", error.Code);
    }

    private static Task<AppleTransactionResolution> Resolve(string environment, AppleTransactionResolution result) =>
        Query(environment, result, gateway => gateway.ResolveAppleTransactionAsync("2", "fixture"));

    private static async Task<T> Query<T>(string environment, object response, Func<RemoteBillingGateway, Task<T>> query)
    {
        using var factory = new TestDbFactory();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        using var http = new HttpClient(new Responder(response));
        var gateway = new RemoteBillingGateway(http, Options.Create(new BillingOptions
        {
            Enabled = true, BaseUrl = "https://billing.example.invalid", Catalog = new CatalogPolicy(),
            ClientId = "fixture", ClientSecret = "test-only", ReturnEnvironment = environment
        }), cache, NullLogger<RemoteBillingGateway>.Instance, new EfBillingCacheGenerationRepository(factory));
        return await query(gateway);
    }

    private sealed class Responder(object response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            var path = request.RequestUri!.AbsolutePath;
            Assert.True(path is "/oauth/token" or "/internal/apple/purchase-context" or "/internal/apple/transactions/resolve");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = path == "/oauth/token"
                    ? JsonContent.Create(new { access_token = "fixture", token_type = "Bearer", expires_in = 300 })
                    : JsonContent.Create(response)
            });
        }
    }
}
