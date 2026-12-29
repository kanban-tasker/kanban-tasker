using System.Net;
using System.Net.Http.Json;
using KanbanTasker.Api.Billing;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.DataAccess.Repositories.Ef;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Tests;

public sealed class BillingPlayReceiptTests
{
    [Theory]
    [InlineData("deletion", "account.delete")]
    [InlineData("contact", "account.contact")]
    [InlineData("mutations/id/GooglePlay", "google_play.verify")]
    [InlineData("mutations/id/Apple", "apple.verify")]
    [InlineData("mutations/id/Checkout", "checkout.finalize")]
    [InlineData("mutations/id/Reserve", "usage.reserve")]
    [InlineData("mutations/id/Commit", "usage.commit")]
    [InlineData("mutations/id/Release", "usage.release")]
    [InlineData("mutations/id/Contact", "account.contact")]
    [InlineData("mutations/id/GooglePlay/reconcile", "mutation.reconcile")]
    [InlineData("mutations/id/unrecognized", "other")]
    public void OnlyActualDeletionIsReportedAsDeletion(string suffix, string operation) =>
        Assert.Equal(operation, RemoteBillingGateway.ClassifyOperation("/internal/accounts/1/" + suffix));

    [Theory]
    [InlineData(503, "google_play_verification_not_started", true)]
    [InlineData(503, "google_play_operation_busy", false)]
    [InlineData(503, "billing_unavailable", false)]
    [InlineData(500, "google_play_verification_not_started", false)]
    [InlineData(403, "test_purchase_not_authorized", false)]
    public async Task OnlyARejectedClaimReleasesItsOwnCacheBarrier(int status, string code, bool rejected)
    {
        using var factory = new TestDbFactory();
        using var db = factory.CreateDbContext();
        db.UserProfiles.Add(new UserProfileEntity { Id = 1, SubjectId = "customer" });
        await db.SaveChangesAsync();
        var generations = new EfBillingCacheGenerationRepository(factory);
        var pending = await generations.BeginMutationAsync(1, BillingCacheMutationKind.GooglePlay, default, 1);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var handler = new PlayFailure((HttpStatusCode)status, code);
        using var http = new HttpClient(handler);
        var gateway = new RemoteBillingGateway(http, Options.Create(new BillingOptions
        {
            Enabled = true, BaseUrl = "https://billing.example.invalid", Catalog = new CatalogPolicy(),
            ClientId = "fixture", ClientSecret = "test-only"
        }), cache, NullLogger<RemoteBillingGateway>.Instance, generations);

        var failure = await Assert.ThrowsAsync<BillingGatewayException>(() =>
            gateway.VerifyGooglePlayPurchaseAsync("1", "test@example.invalid", "Tester",
                new("test-token", "example", "subscription")));

        Assert.Equal(status, (int)failure.StatusCode);
        Assert.Equal(rejected ? "google_play_operation_busy" : code, failure.Code);
        Assert.Equal("test-trace", failure.TraceId);
        Assert.Equal(TimeSpan.FromSeconds(3), failure.RetryAfter);
        Assert.Equal(1, handler.Verifications);
        var remaining = await db.BillingCacheMutations.AsNoTracking().Select(row => row.Id).ToListAsync();
        Assert.Contains(pending, remaining);
        Assert.Equal(rejected ? 1 : 2, remaining.Count);
        await generations.CompleteMutationAsync(1, pending, default);
        Assert.Equal(!rejected, (await generations.ReadStampAsync(1, default))!.BypassCache);
    }

    private sealed class PlayFailure(HttpStatusCode status, string code) : HttpMessageHandler
    {
        public int Verifications { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath == "/oauth/token")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { access_token = "fixture", token_type = "Bearer", expires_in = 300 })
                });

            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Matches("^/internal/accounts/1/mutations/[a-f0-9-]+/GooglePlay$", request.RequestUri.AbsolutePath);
            Verifications++;
            var response = new HttpResponseMessage(status)
            {
                Content = JsonContent.Create(new { code, status = (int)status, traceId = "test-trace", detail = "Busy" })
            };
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(3));
            return Task.FromResult(response);
        }
    }
}
