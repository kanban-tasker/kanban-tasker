using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteAiConversationPagingTests
{
    [Theory]
    [InlineData(9, 3)]
    [InlineData(8, 99)]
    [InlineData(8, 0)]
    public async Task ForeignSummaryCannotBecomeSelectedScalar(long returnedId, int returnedWorkspace)
    {
        using var handler = new Handler(request => Task.FromResult(Json<object>(
            request.RequestUri!.AbsolutePath.EndsWith("capabilities")
                ? new PagingCapabilitiesDto(1, 50, 100, ["ai-messages"])
                : new AiConversationSummaryDto { Id = returnedId, WorkspaceId = returnedWorkspace })));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(handler).GetSummaryAsync(8, default, new(7, 0)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(99)]
    public async Task ForeignMessagePageCannotReplaceAcceptedTranscript(long foreignParent)
    {
        var malformed = false;
        using var handler = new Handler(request => Task.FromResult(Json<object>(
            request.RequestUri!.AbsolutePath.EndsWith("capabilities")
                ? new PagingCapabilitiesDto(1, 50, 100, ["ai-messages"])
                : new PageDto<AiConversationMessageDto>(
                    [new() { Id = 100, ConversationId = 8 },
                        new() { Id = 99, ConversationId = malformed ? foreignParent : 8 }], null, "v1", 2))));
        var store = Create(handler);
        var window = new KanbanTasker.Presentation.Paging.AiHistoryWindowCollection<AiConversationMessageDto>(row => row.Id);
        window.Reset((_, token) => store.GetMessagesPageAsync(8, new(), token, new(7, 0)), () => true,
            () => new(null, new HashSet<long>()));
        await window.LoadMoreAsync();
        var accepted = window.Items.ToArray();
        malformed = true;
        await window.RefreshAsync();
        Assert.Equal(accepted, window.Items);
        Assert.Equal(2, window.TotalCount);
        Assert.Equal("v1", window.CollectionVersion);
        Assert.True(window.HasError);
        Assert.False(window.IsAccessDenied);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RealInt64MessageSeeksRetainParentAndSeekOnCursorContinuation(bool before)
    {
        const long parent = 5_000_000_900;
        const long id = 5_000_000_100;
        var paths = new List<string>();
        using var handler = new Handler(request =>
        {
            paths.Add(request.RequestUri!.PathAndQuery);
            return Task.FromResult(Json<object>(request.RequestUri.AbsolutePath.EndsWith("capabilities")
                ? new PagingCapabilitiesDto(1, 50, 100, ["ai-messages", "ai-message-anchors", "ai-message-before-anchors"])
                : new PageDto<AiConversationMessageDto>([new() { Id = id, ConversationId = parent }], null, "v1", IsAnchoredWindow: true)));
        });
        await Create(handler).GetMessagesPageAsync(parent, new() { PageSize = 50, Cursor = "seek cursor" }, default, new(7, 0),
            anchorMessageId: before ? null : id, beforeMessageId: before ? id : null);
        Assert.Equal(2, paths.Count);
        Assert.Contains($"/conversations/{parent}/messages?", paths[1]);
        Assert.Contains($"{(before ? "beforeMessageId" : "anchorMessageId")}={id}", paths[1]);
        Assert.Contains("cursor=seek%20cursor", paths[1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingMessageSeekCapabilityStopsBeforeDataDispatch(bool before)
    {
        var count = 0;
        using var handler = new Handler(_ =>
        {
            count++;
            return Task.FromResult(Json(new PagingCapabilitiesDto(1, 50, 100, ["ai-messages"])));
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(handler).GetMessagesPageAsync(9, new(), default, new(7, 0),
            anchorMessageId: before ? null : 5_000_000_100, beforeMessageId: before ? 5_000_000_100 : null));
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task MessageSummaryPageAndContextUsePinnedOwnerWithoutFullHistoryEndpoint()
    {
        var paths = new List<string>();
        using var handler = new Handler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            var path = request.RequestUri!.AbsolutePath;
            paths.Add(path);
            if (path.EndsWith("capabilities", StringComparison.Ordinal))
                return Task.FromResult(Json(new PagingCapabilitiesDto(1, 50, 100, ["ai-messages"])));
            if (path.EndsWith("summary", StringComparison.Ordinal))
                return Task.FromResult(Json(new AiConversationSummaryDto { Id = 8, WorkspaceId = 3 }));
            if (path.EndsWith("context", StringComparison.Ordinal))
                return Task.FromResult(Json(new AiConversationContextDto(new() { Id = 8, WorkspaceId = 3 },
                    [new() { Role = "user", Content = "Authoritative context" }], "first-80-created-at-id-v1")));
            Assert.EndsWith("/messages", path);
            return Task.FromResult(Json(new PageDto<AiConversationMessageDto>([new() { Id = 100, ConversationId = 8 }], "older", "v1", 100)));
        });
        var store = Create(handler);
        Assert.Equal(8, (await store.GetSummaryAsync(8, default, new(7, 0))).Id);
        Assert.Equal(100, Assert.Single((await store.GetMessagesPageAsync(8, new(), default, new(7, 0))).Items).Id);
        Assert.Equal("Authoritative context", Assert.Single((await store.GetContextAsync(8, default, new(7, 0))).Messages).Content);
        Assert.Equal(4, paths.Count);
        Assert.Single(paths, path => path.EndsWith("/paging/capabilities", StringComparison.Ordinal));
        Assert.Single(paths, path => path.EndsWith("/summary", StringComparison.Ordinal));
        Assert.Single(paths, path => path.EndsWith("/messages", StringComparison.Ordinal));
        Assert.Single(paths, path => path.EndsWith("/context", StringComparison.Ordinal));
        Assert.DoesNotContain(paths, path => path.EndsWith("/conversations/8", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AbsentCapabilityCannotFabricateCompleteMessageHistory()
    {
        var count = 0;
        using var handler = new Handler(_ => Task.FromResult(++count == 1 ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : Json(new AiConversationDetailDto
            {
                Id = 8,
                Messages = [new() { Id = 1 }, new() { Id = 2 }]
            })));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(handler).GetMessagesPageAsync(8, new(), default, new(7, 0)));
        Assert.Equal(1, count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task HistoryDependencyOrAuthorizationFailureDoesNotUseLegacy(HttpStatusCode status)
    {
        var count = 0;
        using var handler = new Handler(_ => { count++; return Task.FromResult(new HttpResponseMessage(status)); });
        await Assert.ThrowsAsync<KanbanApiException>(() => Create(handler).GetMessagesPageAsync(8, new(), default, new(7, 0)));
        Assert.Equal(1, count);
    }
}
