using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.DataMode;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task BoardAnchorRequiresCapabilityAndMatchingWindow(bool supported, bool anchored)
    {
        var reads = 0;
        using var transport = new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, supported ? ["boards", "board-anchors", "board-before-anchors"] : ["boards"]));
            reads++;
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            Assert.Contains("anchorBoardId=80", request.RequestUri.Query);
            return Json(new PageDto<BoardSummaryDto>([], null, "v1", 80) { IsAnchoredWindow = anchored });
        });
        var read = () => Create(transport).ReadBoardsPageAsync(11, new(), new(), default, new(7, 1), 80);
        if (supported && anchored) Assert.True((await read()).IsAnchoredWindow);
        else await Assert.ThrowsAsync<InvalidOperationException>(read);
        Assert.Equal(supported ? 1 : 0, reads);
    }
    [Fact]
    public async Task PageAndMetadataUsePinnedOwnerAndNeverReadTaskCollections()
    {
        var paths = new List<string>();
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            paths.Add(request.RequestUri!.PathAndQuery);
            if (request.RequestUri.AbsolutePath.EndsWith("capabilities")) return Json(new PagingCapabilitiesDto(1, 50, 100, ["boards", "board-before-anchors"]));
            if (request.RequestUri.AbsolutePath.EndsWith("metadata"))
                return Json(new BoardMetadataDto(7, 11, "Board", new string('n', 2000), DateTimeOffset.UtcNow, null));
            Assert.Equal("/api/v1/workspaces/11/boards", request.RequestUri.AbsolutePath);
            return Json(new PageDto<BoardSummaryDto>([], "next", "v1", 80));
        });
        var reader = Create(transport);
        var page = await reader.ReadBoardsPageAsync(11, new(), new() { Query = "far match", Archive = "all" }, default, new(7, 1));
        var detail = await reader.ReadBoardMetadataAsync(11, 7, default, new(7, 1));
        Assert.Equal(80, page.TotalCount);
        Assert.Equal(2000, detail.Notes.Length);
        Assert.Equal(3, paths.Count);
        Assert.Contains("query=far%20match", paths[1]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task FailureCannotCauseFullCatalogFallback(HttpStatusCode status)
    {
        var requests = 0;
        using var transport = new Handler(_ => { requests++; return new(status); });
        await Assert.ThrowsAsync<KanbanApiException>(() => Create(transport).ReadBoardsPageAsync(11, new(), new(), default, new(7, 1)));
        Assert.Equal(1, requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    public async Task MissingContractNeverReadsOrFabricatesCompleteBoardCatalog(HttpStatusCode status)
    {
        var requests = 0;
        using var transport = new Handler(_ => { requests++; return new(status); });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(transport).ReadBoardsPageAsync(11, new(),
            new() { Query = "match", Archive = "archived" }, default, new(7, 1)));
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task MissingReverseCapabilityStopsBeforeAnEvictableBoardCatalogRead()
    {
        var calls = 0;
        using var transport = new Handler(_ => { calls++; return Json(new PagingCapabilitiesDto(1, 50, 100, ["boards", "board-anchors"])); });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(transport).ReadBoardsPageAsync(11, new(), new(), default, new(7, 1)));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task BeforeBoardReadsUseExclusiveIdentityAndPinnedOwner()
    {
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, ["boards", "board-before-anchors"]));
            Assert.Contains("beforeBoardId=80", request.RequestUri.Query);
            Assert.DoesNotContain("anchorBoardId", request.RequestUri.Query);
            return Json(new PageDto<BoardSummaryDto>([], null, "v1", 100, IsAnchoredWindow: true));
        });
        var page = await Create(transport).ReadBoardsPageAsync(11, new(), new(), default, new(7, 1), beforeBoardId: 80);
        Assert.True(page.IsAnchoredWindow);
    }

    private static RemoteBoardReadService Create(HttpMessageHandler transport, TimeProvider? clock = null)
    {
        var handler = new AuthHeaderHandler(new TokenProvider("ambient-token")) { InnerHandler = transport };
        return new(new KanbanApiClient(new HttpClient(handler) { BaseAddress = new("https://paging.test/") }),
            DispatchProxy.Create<IWorkspaceContext, BoardsDiscoveryPagingTests.Source>(),
            DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>(), new TokenProvider("owner-token"), clock);
    }

    private sealed class TokenProvider(string token) : IApiAccessTokenProvider
    {
        public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(token);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }

    private static HttpResponseMessage Json<T>(T body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
}
