using System.Net;
using System.Net.Http.Json;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.DataMode;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class BoardReadAvailabilityTests
{
    [Theory]
    [InlineData(HttpStatusCode.PaymentRequired, "unavailable", true)]
    [InlineData(HttpStatusCode.TooManyRequests, null, true)]
    [InlineData(HttpStatusCode.PaymentRequired, "expired", false)]
    public async Task BoardReadsDistinguishTemporaryBillingFailureFromEndedAccess(HttpStatusCode status, string? billingState, bool transient)
    {
        using var http = new HttpClient(new Handler(status, billingState)) { BaseAddress = new("https://disposable.invalid") };
        var service = new RemoteBoardReadService(new(http), new Workspace());
        Func<Task>[] reads = [() => service.GetBoardsAsync(), () => service.GetColumnsAsync(1),
            () => service.SearchTasksAsync(new()), () => service.GetTagsAsync()];
        foreach (var read in reads)
        {
            if (transient)
            {
                var error = await Assert.ThrowsAsync<CloudSessionRefreshUnavailableException>(read);
                Assert.DoesNotContain("ended", error.Message);
                Assert.DoesNotContain("Renew", error.Message);
                Assert.IsType<KanbanApiException>(error.InnerException);
            }
            else await Assert.ThrowsAsync<CloudWorkspaceAccessRequiredException>(read);
        }
    }

    private sealed class Workspace : IWorkspaceContext { public int? CurrentWorkspaceId => 5; }

    private sealed class Handler(HttpStatusCode status, string? billingState) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            { Content = JsonContent.Create(new { error = "Synthetic billing response", feature = "workspace_access", billingState }) });
    }
}
