using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteAiConversationPagingTests
{
    [Fact]
    public async Task ExchangesUsePinnedOwnerAndBoundedRoutes()
    {
        var paths = new List<string>();
        using var handler = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            var path = request.RequestUri!.AbsolutePath;
            paths.Add(path);
            if (path.EndsWith("capabilities", StringComparison.Ordinal))
                return Task.FromResult(Json(new PagingCapabilitiesDto(1, 50, 100, ["ai-exchanges"])));
            var result = new AiConversationExchangeResultDto(new() { Id = 8, WorkspaceId = 3 }, new() { Id = 100 }, new() { Id = 101 });
            return Task.FromResult(path.EndsWith("/send", StringComparison.Ordinal)
                ? Json(result) : Json(new AiConversationExchangeStatusDto("completed", "", null, result)));
        });
        var store = Create(handler);
        Assert.True(await store.SupportsExchangesAsync(default, new(7, 0)));
        Assert.Equal(101, (await store.SendExchangeAsync(8, new() { Content = "Hello", ClientMessageId = "request" }, default, new(7, 0))).AssistantMessage.Id);
        Assert.Equal("completed", (await store.GetExchangeStatusAsync(8, "request", default, new(7, 0))).State);
        Assert.Equal(3, paths.Count);
        Assert.All(paths.Skip(1), path => Assert.StartsWith("/api/v1/workspaces/3/ai/conversations/8/messages/", path));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task ExchangeCapabilityErrorsNeverFallBack(HttpStatusCode status)
    {
        using var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage(status)));
        await Assert.ThrowsAsync<KanbanApiException>(() => Create(handler).SupportsExchangesAsync(default, new(7, 0)));
    }

    [Fact]
    public async Task MissingOrIncompatibleContractCannotAuthorizeAnOldExchange()
    {
        using var missing = new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(missing).SupportsExchangesAsync(default, new(7, 0)));
        using var incompatible = new Handler(_ => Task.FromResult(Json(new PagingCapabilitiesDto(1, 50, 100, ["ai-messages"]))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(incompatible).SupportsExchangesAsync(default, new(7, 0)));
    }
}
