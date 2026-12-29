using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.Ai;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class AiWorkspaceContextPagingTests
{
    [Fact]
    public async Task CloudSnapshotUsesBoundedEndpointAndServerActivityInsteadOfLocalCache()
    {
        using var handler = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities")) return Json(new PagingCapabilitiesDto(1, 50, 100, ["ai-workspace-context"]));
            Assert.EndsWith("/workspaces/11/ai/workspace-context", request.RequestUri.AbsolutePath);
            Assert.Contains("profile=winui-v1", request.RequestUri.Query);
            return Json(Snapshot());
        });
        var provider = Create(handler, out _);
        var message = await provider.BuildContextMessageAsync();
        Assert.Equal("system", message.Role);
        Assert.Contains("Task 8: Server task", message.Content);
        Assert.Contains("checklist=done:Server step", message.Content);
        Assert.Contains("Activity 15: task=908", message.Content);
        Assert.Contains("199 additional active tasks were omitted", message.Content);
        Assert.DoesNotContain("Old cached activity", message.Content);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task CloudContextErrorsCannotTriggerFullLegacyEnumeration(HttpStatusCode status)
    {
        using var handler = new Handler(_ => new(status));
        await Assert.ThrowsAsync<KanbanApiException>(() => Create(handler, out _).BuildContextMessageAsync());
    }

    [Fact]
    public async Task OversizeContextRequiresNarrowingRatherThanEmptySnapshot()
    {
        using var handler = new Handler(request => request.RequestUri!.AbsolutePath.EndsWith("capabilities")
            ? Json(new PagingCapabilitiesDto(1, 50, 100, ["ai-workspace-context"]))
            : new(HttpStatusCode.Conflict) { Content = JsonContent.Create(new { code = "ai_context_scope_too_large", message = "Select a board." }) });
        await Assert.ThrowsAsync<AiWorkspaceContextScopeException>(() => Create(handler, out _).BuildContextMessageAsync());
    }

    [Fact]
    public async Task AccountChangeDuringSnapshotCannotReturnAnotherAccountsContext()
    {
        WorkspacesViewModelTests.SessionProxy? state = null;
        using var handler = new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities")) return Json(new PagingCapabilitiesDto(1, 50, 100, ["ai-workspace-context"]));
            state!.Generation++;
            return Json(Snapshot());
        });
        var provider = Create(handler, out state);
        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.BuildContextMessageAsync());
    }

    private static AiWorkspaceContextDto Snapshot() => new(11, "Workspace", "winui-v1", "v1", 200,
        [new(7, "Server board", [new(1, "Todo", 0)])],
        [new(8, 7, "Server task", "Todo", "High", "tag", 1024, null, null, null,
            [new() { Id = 15, TaskId = 8, AuthorDisplayName = "User", Body = "Server activity" }],
            [new(1, "Server step", true, 0)])])
        {
            ActivityEntries = [new() { Id = 15, TaskId = 908, AuthorDisplayName = "User", Body = "Server activity from an off-page task" }]
        };

    [Fact]
    public async Task ContextChoicesUseServerFilteredPagesWithoutEnumeratingAllBoards()
    {
        using var handler = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities")) return Json(new PagingCapabilitiesDto(1, 50, 100, ["boards", "board-anchors", "board-before-anchors"]));
            Assert.EndsWith("/workspaces/11/boards", request.RequestUri.AbsolutePath);
            Assert.Contains("query=Other%20board", request.RequestUri.Query);
            Assert.Contains("cursor=next", request.RequestUri.Query);
            return Json(new PageDto<BoardSummaryDto>([new(99, 11, "Other board", "", DateTimeOffset.UtcNow, null, 0)], null, "v1", 51));
        });
        var page = await Create(handler, out _).ReadContextOptionsAsync(11, "Other board", new() { Cursor = "next" }, new(7, 1), default);
        Assert.Equal(99, Assert.Single(page.Items).Id);
        Assert.Equal(51, page.TotalCount);
    }

    private static AiWorkspaceContextProvider Create(HttpMessageHandler handler, out WorkspacesViewModelTests.SessionProxy state,
        IRecentTaskActivityContextStore? activity = null)
    {
        var session = DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
        state = (WorkspacesViewModelTests.SessionProxy)(object)session;
        return new(DispatchProxy.Create<IBoardServices, ForbiddenLegacy>(), DispatchProxy.Create<ITaskServices, ForbiddenLegacy>(),
            activity ?? DispatchProxy.Create<IRecentTaskActivityContextStore, ForbiddenLegacy>(),
            new KanbanApiClient(new HttpClient(new AuthHeaderHandler(new Tokens()) { InnerHandler = handler }) { BaseAddress = new("https://paging.test/") }),
            DispatchProxy.Create<IWorkspaceContext, BoardsDiscoveryPagingTests.Source>(), session, new Tokens(),
            DispatchProxy.Create<IWorkspaceDataModeService, BoardsDiscoveryPagingTests.Source>());
    }

    public class ForbiddenLegacy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => throw new InvalidOperationException("Legacy enumeration must not run.");
    }

    private sealed class Tokens : IApiAccessTokenProvider
    {
        public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>("owner-token");
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }

    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
}
