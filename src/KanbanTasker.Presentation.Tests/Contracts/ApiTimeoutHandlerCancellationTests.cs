using System.Net;
using KanbanTasker.Api.Client;
using Microsoft.Extensions.Options;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class ApiTimeoutHandlerCancellationTests
{
    [Fact]
    public async Task CallerCancellationRemainsCancellationEvenForSuppressedAvailabilityReads()
    {
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = CreateClient(entered);
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/api/v1/agenda/schedule");
        request.Options.Set(ApiRequestOptions.SuppressUnavailableException, true);

        var response = client.SendAsync(request, cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => response);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActualTimeoutRetainsItsExistingAvailabilityPolicy(bool suppressUnavailable)
    {
        using var client = CreateClient(new TaskCompletionSource(), timeoutSeconds: 1);
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/api/v1/agenda/schedule");
        request.Options.Set(ApiRequestOptions.SuppressUnavailableException, suppressUnavailable);

        if (suppressUnavailable)
        {
            using var response = await client.SendAsync(request).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("Request timed out", response.ReasonPhrase);
        }
        else
        {
            await Assert.ThrowsAsync<TimeoutException>(() => client.SendAsync(request).WaitAsync(TimeSpan.FromSeconds(5)));
        }
    }

    private static HttpClient CreateClient(TaskCompletionSource entered, int timeoutSeconds = 30) => new(
        new ApiTimeoutHandler(Options.Create(new ApiClientOptions { TimeoutSeconds = timeoutSeconds }))
        {
            InnerHandler = new PendingReadHandler(entered)
        });

    private sealed class PendingReadHandler(TaskCompletionSource entered) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
