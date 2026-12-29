using System.Net;
using System.Text;
using KanbanTasker.Api.Client;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class BillingOverviewRetryTests
{
    private const string Changed = """{"code":"billing_access_refresh_required","billingState":"unavailable"}""";

    [Fact]
    public async Task HealthyOverviewUsesOnlyOneRequest()
    {
        var handler = new Handler((_, _) => Json(HttpStatusCode.OK, """
            {"billingEnabled":false,"plans":[],"status":{"subscriptionStatus":"disabled"},"entitlements":{}}
            """));
        using var http = Client(handler);
        var overview = await new KanbanApiClient(http).GetBillingOverviewForAccountAsync(
            false, "account-a", () => throw new InvalidOperationException("Unexpected retry"), CancellationToken.None);
        Assert.Equal(1, handler.Count);
        Assert.False(overview?.BillingEnabled);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RereadsOnlyTheOriginalPinnedOverview(bool refresh)
    {
        var checkedOwner = false;
        var handler = new Handler((request, attempt) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(refresh ? "?refresh=true" : "", request.RequestUri!.Query);
            Assert.Equal("/api/v1/billing/overview", request.RequestUri.AbsolutePath);
            Assert.True(request.Options.TryGetValue(ApiRequestOptions.PinnedAccessToken, out var pinned));
            Assert.Equal("account-a", pinned);
            if (attempt == 1) return Unavailable();
            Assert.True(checkedOwner);
            return Json(HttpStatusCode.OK, """
                {"billingEnabled":true,"plans":[],"status":{"accountId":"7","planCode":"free"},
                 "entitlements":{"accountId":"7","features":{"workspace_access":false}}}
                """);
        });
        using var http = Client(handler);
        var overview = await new KanbanApiClient(http).GetBillingOverviewForAccountAsync(
            refresh, "account-a", () => checkedOwner = true, CancellationToken.None);
        Assert.Equal(2, handler.Count);
        Assert.Equal("free", overview?.Status.PlanCode);
        Assert.Equal("7", overview?.Entitlements.AccountId);
    }

    [Theory]
    [InlineData(Changed, "0", 2)]
    [InlineData(Changed, "60", 1)]
    [InlineData(Changed, "invalid", 1)]
    [InlineData("""{"code":"billing_cache_authority_unavailable"}""", "1", 1)]
    [InlineData("[]", "1", 1)]
    [InlineData("unavailable", "1", 1)]
    public async Task DoesNotLoopOrTrustAnUnrelatedError(string body, string header, int expected)
    {
        var handler = new Handler((_, _) => Unavailable(body, header));
        using var http = Client(handler);
        var result = await new KanbanApiClient(http).GetBillingOverviewForAccountAsync(
            true, "account-a", () => { }, CancellationToken.None);
        Assert.Null(result);
        Assert.Equal(expected, handler.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.PaymentRequired)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task HonorsDenialAndThrottlingOnSecondRead(HttpStatusCode status)
    {
        var handler = new Handler((_, attempt) => attempt == 1 ? Unavailable() : Json(status, "{}"));
        using var http = Client(handler);
        var failure = await Assert.ThrowsAsync<KanbanApiException>(() =>
            new KanbanApiClient(http).GetBillingOverviewForAccountAsync(true, "account-a", () => { }, CancellationToken.None));
        Assert.Equal(status, failure.StatusCode);
        Assert.Equal(2, handler.Count);
    }

    [Fact]
    public async Task SupersededReadWithoutHeaderUsesOneSecond()
    {
        using var response = Json(HttpStatusCode.ServiceUnavailable, Changed);
        var problem = await KanbanApiException.FromResponseAsync(response, CancellationToken.None);
        Assert.Equal(TimeSpan.FromSeconds(1), problem.RetryAfter);
    }

    [Fact]
    public async Task SwitchedAccountStopsTheSecondRequest()
    {
        var handler = new Handler((_, _) => Unavailable());
        using var http = Client(handler);
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            new KanbanApiClient(http).GetBillingOverviewForAccountAsync(true, "account-a",
                () => throw new OperationCanceledException(), CancellationToken.None));
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task CancelDuringServerDelayStopsTheSecondRequest()
    {
        var handler = new Handler((_, _) => Unavailable(Changed, "5"));
        using var http = Client(handler);
        using var cts = new CancellationTokenSource();
        var pending = new KanbanApiClient(http).GetBillingOverviewForAccountAsync(true, "account-a",
            () => Assert.Fail("The retry was canceled"), cts.Token);
        Assert.False(pending.IsCompleted);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(1, handler.Count);
    }

    private static HttpClient Client(HttpMessageHandler handler) => new(handler) { BaseAddress = new("https://api.example.test") };

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Unavailable(string body = Changed, string header = "0")
    {
        var response = Json(HttpStatusCode.ServiceUnavailable, body);
        response.Headers.TryAddWithoutValidation("Retry-After", header);
        return response;
    }

    private sealed class Handler(Func<HttpRequestMessage, int, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public int Count { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(reply(request, ++Count));
    }
}
