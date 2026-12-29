using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.Workspaces;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class RemoteWorkspacePagingTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task WorkspaceAnchorRequiresCapabilityAndMatchingWindow(bool supported, bool anchored)
    {
        var reads = 0;
        using var transport = new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, supported ? ["workspaces", "workspace-anchors", "workspace-before-anchors"] : ["workspaces"]));
            reads++;
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            Assert.Contains("anchorWorkspaceId=80", request.RequestUri.Query);
            return Json(new PageDto<WorkspaceDto>([], null, "v1", 80) { IsAnchoredWindow = anchored });
        });
        var read = () => Create(transport).ReadPageAsync(new(), new(), default, new(7, 1), 80);
        if (supported && anchored) Assert.True((await read()).IsAnchoredWindow);
        else await Assert.ThrowsAsync<InvalidOperationException>(read);
        Assert.Equal(supported ? 1 : 0, reads);
    }
    [Fact]
    public async Task InitialSelectionRequestsOnlyTheFirstPageAndDetailLookupUsesPinnedIdentity()
    {
        var paths = new List<string>();
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            var path = request.RequestUri!.AbsolutePath;
            paths.Add(path);
            if (path.EndsWith("capabilities", StringComparison.Ordinal)) return Json(new PagingCapabilitiesDto(1, 50, 100, ["workspaces", "workspace-before-anchors"]));
            if (path.EndsWith("/77", StringComparison.Ordinal)) return Json(new WorkspaceDto { Id = 77, Name = "Preferred outside first page" });
            Assert.Equal("/api/v1/workspaces", path);
            return Json(new PageDto<WorkspaceDto>([new() { Id = 1 }], "unread", "v1", 100));
        });
        var source = Create(transport);
        var catalog = await source.LoadInitialWorkspacesAsync(account: new(7, 1));
        Assert.True(catalog.IsAvailable);
        Assert.Single(catalog.Workspaces);
        Assert.Equal(2, paths.Count);
        var preferred = await source.FindWorkspaceAsync(77, account: new(7, 1));
        Assert.Equal(77, preferred?.Id);
        Assert.Equal(3, paths.Count);
    }

    [Fact]
    public async Task MissingWorkspaceDetailReturnsNullWithoutFallingBackToCatalog()
    {
        var requests = 0;
        using var transport = new Handler(_ => { requests++; return new(HttpStatusCode.NotFound); });
        Assert.Null(await Create(transport).FindWorkspaceAsync(77, account: new(7, 1)));
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task AdvertisedPageUsesPinnedOwnerAndCompleteServerSearchScope()
    {
        var paths = new List<string>();
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            paths.Add(request.RequestUri!.PathAndQuery);
            return paths.Count == 1
                ? Json(new PagingCapabilitiesDto(1, 50, 100, ["workspaces", "workspace-before-anchors"]))
                : Json(new PageDto<WorkspaceDto>([new() { Id = 77 }], "next", "v1", 60, new(80, 12)));
        });
        var page = await Create(transport).ReadPageAsync(new() { Cursor = "cursor" },
            new() { Query = "far match", Archive = "archived" }, account: new(7, 1));
        Assert.Equal(77, Assert.Single(page.Items).Id);
        Assert.Contains("query=far%20match", paths[1]);
        Assert.Contains("archive=archived", paths[1]);
        Assert.Contains("cursor=cursor", paths[1]);
        Assert.Equal(new PageCountsDto(80, 12), page.Counts);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    public async Task MissingContractNeverEnumeratesOrFabricatesWorkspaceCatalog(HttpStatusCode status)
    {
        var requests = 0;
        using var transport = new Handler(_ => { requests++; return new(status); });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(transport).ReadPageAsync(new(),
            new() { Query = "target", Archive = "archived" }, account: new(7, 1)));
        Assert.Equal(1, requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task DependencyOrAccessFailureDoesNotFallBack(HttpStatusCode status)
    {
        var requests = 0;
        using var transport = new Handler(_ => { requests++; return new(status); });
        await Assert.ThrowsAsync<KanbanApiException>(() => Create(transport).ReadPageAsync(new(), new(), account: new(7, 1)));
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task MissingReverseContractFailsBeforeAnEvictableCatalogRead()
    {
        var requests = 0;
        using var transport = new Handler(_ =>
        {
            requests++;
            return Json(new PagingCapabilitiesDto(1, 50, 100, ["workspaces", "workspace-anchors"]));
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(transport).ReadPageAsync(new(), new(), account: new(7, 1)));
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task PrecedingWindowUsesExclusiveRealIdAndPinnedOwner()
    {
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, ["workspaces", "workspace-before-anchors"]));
            Assert.Contains("beforeWorkspaceId=80", request.RequestUri.Query);
            Assert.DoesNotContain("anchorWorkspaceId", request.RequestUri.Query);
            return Json(new PageDto<WorkspaceDto>([new() { Id = 79 }], null, "v1", 100, new(90, 10), IsAnchoredWindow: true));
        });
        var page = await Create(transport).ReadPageAsync(new(), new(), account: new(7, 1), beforeWorkspaceId: 80);
        Assert.Equal(79, Assert.Single(page.Items).Id);
        Assert.True(page.IsAnchoredWindow);
    }

    private static RemoteWorkspaceSelectionDataSource Create(HttpMessageHandler transport)
    {
        var handler = new AuthHeaderHandler(new TokenProvider("ambient-token")) { InnerHandler = transport };
        return new(new KanbanApiClient(new HttpClient(handler) { BaseAddress = new("https://paging.test/") }),
            DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>(), new TokenProvider("owner-token"));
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
