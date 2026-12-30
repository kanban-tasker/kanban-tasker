using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanTasker.Api.Billing;
using KanbanTasker.Api.BillingEvents;
using KanbanTasker.Api.Controllers;
using KanbanTasker.Application.Billing;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Ef;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Tests;

public sealed class BillingProductBindingTests
{
    [Fact]
    public void StartupRejectsAmbiguousOrMissingReceivers()
    {
        var options = new BillingOptions();
        Assert.False(options.HasValidProductBinding(true));
        Assert.True(options.HasValidProductBinding(false));
        options.Enabled = true;
        Assert.True(options.HasValidProductBinding(false)); // Read-only service without callbacks.
        Assert.False(options.HasValidProductBinding(true));
        foreach (var invalid in new[] { "", "x", "*", "one,two", " board", "Board", "board\n", new string('a', 121) })
        {
            options.ProductCode = invalid;
            Assert.False(options.HasValidProductBinding(true));
            Assert.False(options.HasValidProductBinding(false));
        }
        options.ProductCode = "studio_17";
        Assert.True(options.HasValidProductBinding(true));
        options.Catalog = new CatalogPolicy();
        Assert.False(options.HasValidProductBinding(true));
        Assert.Equal("kanban_tasker", options.BoundProduct);
        options.ProductCode = null;
        Assert.True(options.HasValidProductBinding(true));
        Assert.Equal("kanban_tasker", options.BoundProduct);
    }

    [Theory]
    [InlineData(false, "example_boards", "studio_monthly", "Studio Monthly")]
    [InlineData(true, "kanban_tasker", "personal_monthly", "Personal Monthly")]
    public async Task OnlySignedMatchingEventsProduceOneEffect(bool managed, string code, string plan, string label)
    {
        using var factory = new TestDbFactory();
        using var db = factory.CreateDbContext();
        db.UserProfiles.Add(new UserProfileEntity { Id = 1, SubjectId = "test", Email = "test@example.invalid" });
        await db.SaveChangesAsync();
        var outbox = new RecordingTransactionalEmailOutbox();
        var options = new BillingOptions
        {
            Enabled = true, Catalog = managed ? new CatalogPolicy() : null, ProductCode = managed ? null : code
        };
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var authenticator = new BillingProductEventAuthenticator(
            Options.Create(new BillingEventsOptions { Enabled = true, Hmac = new() { Secret = key } }),
            NullLogger<BillingProductEventAuthenticator>.Instance);
        var envelope = new BillingProductEventEnvelope("one", 1, code, "1", "subscription.activated",
            "purchase-1", DateTimeOffset.UtcNow, new("stripe", "checkout_session", "example"), new() { ["planCode"] = plan });

        async Task<ObjectResult> Deliver(BillingProductEventEnvelope item, bool signed = true)
        {
            await using var scope = factory.CreateDbContext();
            var processor = new BillingProductEventProcessor(scope, new NullBillingGateway(), outbox,
                NullLogger<BillingProductEventProcessor>.Instance, Options.Create(options));
            var context = new DefaultHttpContext();
            var body = JsonSerializer.Serialize(item, JsonSerializerOptions.Web);
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
            var time = DateTimeOffset.UtcNow.ToString("O");
            context.Request.Headers["X-Billing-Event-Timestamp"] = time;
            if (signed)
            {
                var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes($"{time}.{body}"));
                context.Request.Headers["X-Billing-Event-Signature"] = "sha256=" + Convert.ToHexString(signature).ToLowerInvariant();
            }
            var controller = new InternalBillingEventsController(authenticator, processor,
                NullLogger<InternalBillingEventsController>.Instance) { ControllerContext = new() { HttpContext = context } };
            return Assert.IsAssignableFrom<ObjectResult>((await controller.Post(default)).Result);
        }

        Assert.Equal(401, (await Deliver(envelope, false)).StatusCode);
        foreach (var foreign in new[] { "", code + " ", code.ToUpperInvariant(), managed ? "example_boards" : "kanban_tasker" })
            Assert.Equal(400, (await Deliver(envelope with { ProductCode = foreign })).StatusCode);
        Assert.Empty(await db.BillingProductEventInboxMessages.ToListAsync());
        Assert.Empty(await db.Set<BillingCacheGenerationEntity>().ToListAsync());
        Assert.Equal(200, (await Deliver(envelope)).StatusCode);
        var stamp = (await db.Set<BillingCacheGenerationEntity>().AsNoTracking().SingleAsync()).Generation;
        Assert.Equal("duplicate", Assert.IsType<BillingProductEventResponse>((await Deliver(envelope)).Value).Status);
        Assert.Equal(400, (await Deliver(envelope with { EventType = "subscription.cancel_scheduled" })).StatusCode);
        Assert.Equal(stamp, (await db.Set<BillingCacheGenerationEntity>().AsNoTracking().SingleAsync()).Generation);
        Assert.Equal("processed", (await db.BillingProductEventInboxMessages.SingleAsync()).Status);
        Assert.Equal(label, Assert.Single(outbox.Requests).TemplateData!["planName"]);
    }

    [Fact]
    public async Task ConnectedAttachmentsRespectOperatorSettingsOnCachedPlansAndAccountGrants()
    {
        using var db = new TestDbFactory();
        using (var ctx = db.CreateDbContext())
        {
            ctx.UserProfiles.Add(new UserProfileEntity { Id = 1, SubjectId = "customer" });
            await ctx.SaveChangesAsync();
        }
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var grant = new Dictionary<string, object?>
        {
            ["workspace_access"] = true, ["max_workspaces"] = 7,
            ["attachments.enabled"] = true, ["attachments.storage_bytes"] = 100_000_000_000L
        };
        var fixture = new CatalogHandler
        {
            Entitlements = grant,
            Offers = new[] { new { planCode = "studio", displayName = "Studio", billingInterval = "month", entitlements = grant } }
        };
        using var http = new HttpClient(fixture);
        async Task AssertPolicy(bool enabled, long? ceiling, long expected)
        {
            var gateway = new RemoteBillingGateway(http, Options.Create(new BillingOptions
            {
                Enabled = true, BaseUrl = "https://billing.example.invalid", ProductCode = "example_boards",
                ClientId = "fixture", ClientSecret = "test-only", IndependentAttachments = new(enabled, ceiling)
            }), memory, NullLogger<RemoteBillingGateway>.Instance, new EfBillingCacheGenerationRepository(db));
            var entitlements = await gateway.GetEntitlementsAsync("1");
            Assert.True(entitlements.GetBoolean("workspace_access"));
            Assert.Equal(7, entitlements.GetNumber("max_workspaces"));
            var gate = new BillingFeatureGate(gateway);
            Assert.Equal(new AttachmentStoragePolicy(expected > 0, expected, true), await gate.GetAttachmentStoragePolicyAsync("1"));
            var plan = Assert.Single(await gateway.GetPlansAsync());
            Assert.Equal(expected > 0, plan.EffectiveFeatures["attachments.enabled"]);
            Assert.Equal(expected, plan.EffectiveFeatures["attachments.storage_bytes"]);
            Assert.Equal(expected, plan.Entitlements!["attachments.storage_bytes"]);
        }
        await AssertPolicy(true, null, 100_000_000_000L);
        fixture.Product = "different"; // Any new provider request now fails the product check.
        await AssertPolicy(false, null, 0);
        await AssertPolicy(true, 1_000_000_000L, 1_000_000_000L);
        await AssertPolicy(true, 120_000_000_000L, 100_000_000_000L);
        await AssertPolicy(true, null, 100_000_000_000L);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"attachments.enabled\":true}")]
    [InlineData("{\"attachments.enabled\":false,\"attachments.storage_bytes\":500}")]
    [InlineData("{\"attachments.enabled\":\"true\",\"attachments.storage_bytes\":500}")]
    [InlineData("{\"attachments.enabled\":true,\"attachments.storage_bytes\":null}")]
    [InlineData("{\"attachments.enabled\":true,\"attachments.storage_bytes\":0}")]
    [InlineData("{\"attachments.enabled\":true,\"attachments.storage_bytes\":-4}")]
    [InlineData("{\"attachments.enabled\":true,\"attachments.storage_bytes\":1.5}")]
    [InlineData("{\"attachments.enabled\":true,\"attachments.storage_bytes\":\"500\"}")]
    [InlineData("{\"attachments.enabled\":true,\"attachments.storage_bytes\":9223372036854775808}")]
    public void MissingInvalidOrForbiddenConnectedAllowancesNeverGrantUploads(string json)
    {
        var features = JsonSerializer.Deserialize<Dictionary<string, object?>>(json)!;
        var policy = new IndependentAttachmentPolicy(true, 1024);
        var result = policy.Apply(new BillingEntitlements("boards", "1", "studio", "active", features));
        Assert.False(result.GetBoolean("attachments.enabled"));
        Assert.Equal(0, result.GetLong("attachments.storage_bytes"));
    }

    [Fact]
    public async Task CrossProductReadsCannotReusePaidCacheOrPublishAMismatch()
    {
        using var db = new TestDbFactory();
        using (var ctx = db.CreateDbContext())
        {
            ctx.UserProfiles.Add(new UserProfileEntity { Id = 1, SubjectId = "customer" });
            await ctx.SaveChangesAsync();
        }
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var fixture = new CatalogHandler();
        using var http = new HttpClient(fixture);
        RemoteBillingGateway Gateway(string product) => new(http, Options.Create(new BillingOptions
        {
            Enabled = true, BaseUrl = "https://billing.example.invalid", ProductCode = product,
            ClientId = "fixture", ClientSecret = "test-only"
        }), memory, NullLogger<RemoteBillingGateway>.Instance, new EfBillingCacheGenerationRepository(db));

        var original = Gateway("example_boards");
        var next = Gateway("another_product");
        Assert.False(Assert.Single(await original.GetPlansAsync()).CheckoutAvailable);
        Assert.Equal("studio", (await original.GetStatusAsync("1")).PlanCode);
        Assert.True((await original.GetEntitlementsAsync("1")).GetBoolean("ai_assistant"));
        Assert.Equal(5, (await original.GetUsageSummaryAsync("1")).Remaining);

        foreach (var read in new Func<Task>[]
        {
            () => next.CheckAvailabilityAsync(default), () => next.GetPlansAsync(), () => next.GetStatusAsync("1"),
            () => next.GetEntitlementsAsync("1"), () => next.GetUsageSummaryAsync("1")
        })
        {
            var error = await Assert.ThrowsAsync<BillingGatewayException>(read);
            Assert.Equal("billing_product_mismatch", error.Code);
            Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, error.StatusCode);
        }
        fixture.Product = "another_product";
        Assert.False((await next.GetEntitlementsAsync("1")).GetBoolean("ai_assistant"));
    }

    [Theory]
    [InlineData(false, true, "stripe", "USD", 599, true)]
    [InlineData(false, true, "paypal", "usd", 599, false)]
    [InlineData(false, true, null, "usd", 599, false)]
    [InlineData(false, true, "stripe", "eur", 599, false)]
    [InlineData(false, true, "stripe", "usd", 0, false)]
    [InlineData(false, null, "stripe", "usd", 599, false)]
    [InlineData(true, null, null, "usd", 599, true)]
    [InlineData(true, false, "stripe", "usd", 599, false)]
    public async Task OffersUseSupportedCheckoutAndPreserveManagedRequests(
        bool managed, bool? available, string? provider, string currency, int price, bool expected)
    {
        using var db = new TestDbFactory();
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var fixture = new CatalogHandler
        {
            Managed = managed, Offers = new[] { new { planCode = "studio", displayName = "Studio",
                billingInterval = "month", checkoutAvailable = available, checkoutProvider = provider,
                currency, unitAmount = price, entitlements = new { workspace_access = true } } }
        };
        using var http = new HttpClient(fixture);
        const string url = "https://boards.example.org/account";
        var options = new BillingOptions
        {
            Enabled = true, BaseUrl = "https://billing.example.invalid", ClientId = "fixture", ClientSecret = "test-only",
            Catalog = managed ? new CatalogPolicy() : null, ProductCode = managed ? null : "example_boards",
            ReturnEnvironment = "Test", ReturnDestinations = new() { ["Test"] = [url] }
        };
        var gateway = new RemoteBillingGateway(http, Options.Create(options), memory,
            NullLogger<RemoteBillingGateway>.Instance, new EfBillingCacheGenerationRepository(db));
        var offer = Assert.Single(await gateway.GetPlansAsync());
        Assert.Equal(expected, offer.CheckoutAvailable);
        Assert.NotNull(offer.Features);
        Assert.Contains("workspace_access", offer.Features.Keys);
        if (expected)
        {
            await gateway.CreateCheckoutSessionAsync("1", "test@example.org", "Test", new("studio", url, url));
            Assert.Equal(managed ? null : "stripe", fixture.Provider);
        }
    }

    private sealed class CatalogHandler : HttpMessageHandler
    {
        public string Product { get; set; } = "example_boards";
        public bool Managed { get; init; }
        public object? Offers { get; init; }
        public Dictionary<string, object?>? Entitlements { get; init; }
        public string? Provider { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath != "/oauth/token")
            {
                if (Managed) Assert.False(request.Headers.Contains("X-Billing-Expected-Product"));
                else Assert.Single(request.Headers.GetValues("X-Billing-Expected-Product"));
            }
            if (request.RequestUri?.AbsolutePath == "/internal/checkout-session")
            {
                var data = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
                if (data.TryGetProperty("provider", out var p)) Provider = p.GetString();
                Assert.Equal(!Managed, data.TryGetProperty("provider", out _));
            }
            var paid = Product == "example_boards";
            var planCode = paid ? "studio" : "free";
            object body = request.RequestUri!.AbsolutePath switch
            {
                "/oauth/token" => new { access_token = "local-fixture", token_type = "Bearer", expires_in = 300 },
                "/internal/checkout-session" => new { checkoutUrl = "https://checkout.example.org" },
                "/internal/plans" => new { productCode = Product, plans = Offers ?? new[] { new { planCode, displayName = planCode, billingInterval = "month" } } },
                "/internal/billing-status/1" => new BillingStatus(Product, "1", planCode, "active", null, false, null),
                "/internal/entitlements/1" => new BillingEntitlements(Product, "1", planCode, "active",
                    Entitlements ?? new Dictionary<string, object?> { ["workspace_access"] = true, ["ai_assistant"] = paid }),
                "/internal/usage/summary/1" => new { productCode = Product, accountId = "1", remaining = paid ? 5 : 0 },
                _ => throw new InvalidOperationException("Unexpected request")
            };
            return new HttpResponseMessage { Content = JsonContent.Create(body) };
        }
    }

    [Fact]
    public async Task RecoveryRechecksProductBeforeSendingMail()
    {
        using var factory = new TestDbFactory();
        await using var db = factory.CreateDbContext();
        db.UserProfiles.Add(new UserProfileEntity { Id = 1, SubjectId = "test", Email = "test@example.invalid" });
        var item = BillingProductEventIdentity.Create(new("evt", 1, "previous_product", "1",
            "subscription.activated", "retry", DateTimeOffset.UtcNow, new("stripe", "subscription", "sub"), new()));
        item.CreatedAt = DateTimeOffset.UtcNow;
        db.BillingProductEventInboxMessages.Add(item);
        await db.SaveChangesAsync();
        var outbox = new RecordingTransactionalEmailOutbox();
        var processor = new BillingProductEventProcessor(db, new NullBillingGateway(), outbox,
            NullLogger<BillingProductEventProcessor>.Instance,
            Options.Create(new BillingOptions { Enabled = true, ProductCode = "example_boards" }));
        Assert.Equal("failed", (await processor.ProcessRecordedAsync(item.Id, default)).Status);
        Assert.Empty(outbox.Requests);
        Assert.Empty(await db.TransactionalEmailOutboxMessages.ToListAsync());
    }
}
