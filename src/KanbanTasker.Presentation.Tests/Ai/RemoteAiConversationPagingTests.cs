using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.Ai;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteAiConversationPagingTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(99)]
    public async Task ForeignConversationPageCannotReplaceAcceptedWindow(int foreignWorkspace)
    {
        var malformed = false;
        using var handler = new Handler(request => Task.FromResult(Json<object>(
            request.RequestUri!.AbsolutePath.EndsWith("capabilities")
                ? new PagingCapabilitiesDto(1, 50, 100, ["ai-conversations"])
                : new PageDto<AiConversationSummaryDto>(
                    [new() { Id = 9, WorkspaceId = malformed ? foreignWorkspace : 3 }], null, "v1", 1))));
        var store = Create(handler);
        var window = new KanbanTasker.Presentation.Paging.AiHistoryWindowCollection<AiConversationSummaryDto>(row => row.Id);
        window.Reset((_, token) => store.ListPageAsync(new(), token, new(7, 0)), () => true,
            () => new(null, new HashSet<long>()));
        await window.LoadMoreAsync();
        var accepted = Assert.Single(window.Items);
        malformed = true;
        await window.RefreshAsync();
        Assert.Same(accepted, Assert.Single(window.Items));
        Assert.Equal(1, window.TotalCount);
        Assert.Equal("v1", window.CollectionVersion);
        Assert.True(window.HasError);
        Assert.False(window.IsAccessDenied);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RealInt64ConversationSeeksPreserveAnchorOnContinuationAndRequireSpecificCapability(bool before)
    {
        const long id = 5_000_000_100;
        var paths = new List<string>();
        using var handler = new Handler(request =>
        {
            paths.Add(request.RequestUri!.PathAndQuery);
            return Task.FromResult(Json<object>(request.RequestUri.AbsolutePath.EndsWith("capabilities")
                ? new PagingCapabilitiesDto(1, 50, 100, ["ai-conversations", "ai-conversation-anchors", "ai-conversation-before-anchors"])
                : new PageDto<AiConversationSummaryDto>([new() { Id = id, WorkspaceId = 3 }], null, "v1", IsAnchoredWindow: true)));
        });
        await Create(handler).ListPageAsync(new() { PageSize = 50, Cursor = "seek cursor" }, account: new(7, 0),
            anchorConversationId: before ? null : id, beforeConversationId: before ? id : null);
        Assert.Equal(2, paths.Count);
        Assert.Contains($"{(before ? "beforeConversationId" : "anchorConversationId")}={id}", paths[1]);
        Assert.Contains("cursor=seek%20cursor", paths[1]);
        Assert.Contains("pageSize=50", paths[1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingConversationSeekCapabilityDoesNotDispatchDataOrCompleteFallback(bool before)
    {
        var count = 0;
        using var handler = new Handler(_ =>
        {
            count++;
            return Task.FromResult(Json(new PagingCapabilitiesDto(1, 50, 100, ["ai-conversations"])));
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(handler).ListPageAsync(new(), account: new(7, 0),
            anchorConversationId: before ? null : 5_000_000_100, beforeConversationId: before ? 5_000_000_100 : null));
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task AdvertisedPagingSendsCursorWithPinnedTokenAndNeverLoadsLegacyCollection()
    {
        var requests = new List<string>();
        using var handler = new Handler(request =>
        {
            requests.Add(request.RequestUri!.PathAndQuery);
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            return Task.FromResult(Json<object>(request.RequestUri.AbsolutePath.EndsWith("capabilities")
                ? new PagingCapabilitiesDto(1, 50, 100, ["ai-conversations"])
                : new PageDto<AiConversationSummaryDto>([new() { Id = 9, WorkspaceId = 3 }], "next", "revision", 70)));
        });
        var store = Create(handler);
        var result = await store.ListPageAsync(new() { Cursor = "private cursor" }, account: new(7, 0));
        Assert.Equal(9, Assert.Single(result.Items).Id);
        Assert.Equal(70, result.TotalCount);
        Assert.Equal(2, requests.Count);
        Assert.Contains("/conversations?", requests[1]);
        Assert.Contains("cursor=private%20cursor", requests[1]);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    public async Task AbsentCapabilityCannotTriggerCompleteConversationRead(HttpStatusCode status)
    {
        var paths = new List<string>();
        using var handler = new Handler(request =>
        {
            paths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(paths.Count == 1 ? new HttpResponseMessage(status)
                : Json(new PageDto<AiConversationSummaryDto>([new() { Id = 2 }], null, "v1")));
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(handler).ListPageAsync(new(), account: new(7, 0)));
        Assert.Single(paths);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task CapabilityFailureCannotBypassThroughLegacy(HttpStatusCode status)
    {
        var count = 0;
        using var handler = new Handler(_ => { count++; return Task.FromResult(new HttpResponseMessage(status)); });
        await Assert.ThrowsAsync<KanbanApiException>(() => Create(handler).ListPageAsync(new(), account: new(7, 0)));
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task WorkspaceSwitchDuringCapabilityReadPreventsCollectionRequest()
    {
        var workspace = DispatchProxy.Create<IWorkspaceSelectionService, State>();
        var state = (State)(object)workspace;
        var requests = 0;
        using var handler = new Handler(_ =>
        {
            requests++;
            state.WorkspaceId = 99;
            return Task.FromResult(Json(new PagingCapabilitiesDto(1, 50, 100, ["ai-conversations"])));
        });
        await Assert.ThrowsAsync<OperationCanceledException>(() => Create(handler, workspace).ListPageAsync(new(), account: new(7, 0)));
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task CapabilityWithoutCollectionDoesNotFallBack()
    {
        var requests = 0;
        using var handler = new Handler(_ =>
        {
            requests++;
            return Task.FromResult(Json(new PagingCapabilitiesDto(1, 50, 100, ["boards"])));
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(handler).ListPageAsync(new(), account: new(7, 0)));
        Assert.Equal(1, requests);
    }

    private static RemoteAiConversationStore Create(HttpMessageHandler handler, IWorkspaceSelectionService? workspace = null) =>
        new(new KanbanApiClient(new HttpClient(new AuthHeaderHandler(new Tokens("ambient-token")) { InnerHandler = handler }) { BaseAddress = new Uri("https://paging.test/") }),
            workspace ?? DispatchProxy.Create<IWorkspaceSelectionService, State>(),
            DispatchProxy.Create<IBackendSessionService, State>(), new Tokens());

    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    private sealed class Tokens(string token = "owner-token") : IApiAccessTokenProvider
    {
        public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(token);
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }

    public class State : DispatchProxy
    {
        public int WorkspaceId { get; set; } = 3;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "CommitAccountState")
            {
                if ((int)args![0]! != 7 || (long)args[1]! != 0) throw new OperationCanceledException();
                ((Action)args[2]!)();
                return null;
            }
            return method?.Name switch
            {
                "get_CurrentWorkspaceId" => WorkspaceId,
                "InitializeAsync" => Task.CompletedTask,
                "GetRememberedUser" => new AuthUserDto { Id = 7 },
                "get_AuthenticationGeneration" => 0L,
                _ => throw new NotSupportedException(method?.Name)
            };
        }
    }
}
