using System.Net;
using System.Net.Http.Json;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

internal static class RegionApiFixture
{
    public static KanbanApiClient Create(AiAvailabilityDto? result = null) =>
        CreateDynamic(() => result ?? new(true, null, "synthetic-test"));

    public static KanbanApiClient CreateDynamic(Func<AiAvailabilityDto> result) => new(new HttpClient(
        new Handler(result)) { BaseAddress = new("https://region.test/") });

    private sealed class Handler(Func<AiAvailabilityDto> result) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/api/v1/ai/availability", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result()) });
        }
    }
}
