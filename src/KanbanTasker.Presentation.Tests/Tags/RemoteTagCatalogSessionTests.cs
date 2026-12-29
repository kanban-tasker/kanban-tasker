using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.DataMode;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class RemoteTagCatalogSessionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TagBeforeSeekRequiresCapabilityAndPinsOwner(bool supported)
    {
        var reads = 0;
        using var handler = new Handler(request =>
        {
            Assert.Equal("owner", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, supported ? ["tags", "tag-catalog-anchors"] : ["tags"]));
            reads++;
            Assert.Equal("/api/v1/workspaces/3/tags", request.RequestUri.AbsolutePath);
            Assert.Contains("beforeTagId=9", request.RequestUri.Query);
            Assert.DoesNotContain("anchorTagId", request.RequestUri.Query);
            return Json(new PageDto<TaskTagDto>([], null, "v1", 500, IsAnchoredWindow: true));
        });
        using var session = await Create(handler, out _).OpenTagSessionAsync(3);
        var read = session!.ReadPageAsync("Far", new() { PageSize = 50 }, default, beforeTagId: 9);
        if (supported) await read;
        else await Assert.ThrowsAsync<InvalidOperationException>(() => read);
        Assert.Equal(supported ? 1 : 0, reads);
    }

    [Fact]
    public async Task PageSelectionAndMutationsKeepCapturedTokenAndExactWorkspace()
    {
        var paths = new List<string>();
        using var handler = new Handler(request =>
        {
            Assert.Equal("owner", request.Headers.Authorization?.Parameter);
            paths.Add(request.RequestUri!.AbsolutePath);
            if (paths.Count == 1) return Json(new PagingCapabilitiesDto(1, 50, 100, ["tags"]));
            Assert.StartsWith("/api/v1/workspaces/3/tags", paths[^1]);
            if (request.Method == HttpMethod.Get && paths[^1].EndsWith("/tags")) return Json(new PageDto<TaskTagDto>([Tag()], "next", "v1", 500));
            if (paths[^1].EndsWith("selection")) return Json(new TagSelectionDto("v1", [new("Far", Tag())]));
            return request.Method == HttpMethod.Delete ? new(HttpStatusCode.NoContent) : Json(Tag());
        });
        var factory = Create(handler, out _);
        using var session = await factory.OpenTagSessionAsync(3);
        Assert.NotNull(session);
        Assert.Equal(500, (await session.ReadPageAsync("Far", new(), default)).TotalCount);
        Assert.Single((await session.ReadSelectionAsync("Far", default)).Items);
        await session.SaveAsync(Tag(), default);
        await session.DeleteAsync(9, default);
        Assert.Equal(5, paths.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    public async Task AbsentCapabilityRejectsUnsupportedCloudCatalogWithoutReadingIt(HttpStatusCode status)
    {
        var requests = 0;
        using var handler = new Handler(_ => { requests++; return new(status); });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(handler, out _).OpenTagSessionAsync(3));
        Assert.Equal(1, requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task ErrorsNeverAuthorizeCompatibility(HttpStatusCode status)
    {
        using var handler = new Handler(_ => new(status));
        await Assert.ThrowsAsync<KanbanApiException>(() => Create(handler, out _).OpenTagSessionAsync(3));
    }

    [Fact]
    public async Task PresentButUnadvertisedTagsNeverActivatePartialCatalog()
    {
        using var handler = new Handler(_ => Json(new PagingCapabilitiesDto(1, 50, 100, ["boards"])));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(handler, out _).OpenTagSessionAsync(3));
    }

    [Fact]
    public async Task WorkspaceAwayAndBackDuringReadInvalidatesCapturedSession()
    {
        State? workspace = null;
        using var handler = new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities")) return Json(new PagingCapabilitiesDto(1, 50, 100, ["tags"]));
            workspace!.ChangeWorkspace(4);
            workspace.ChangeWorkspace(3);
            return Json(new PageDto<TaskTagDto>([Tag()], null, "v1", 1));
        });
        var factory = Create(handler, out workspace);
        using var session = await factory.OpenTagSessionAsync(3);
        await Assert.ThrowsAsync<OperationCanceledException>(() => session!.ReadPageAsync("", new(), default));
        Assert.False(session!.IsCurrent);
    }

    [Fact]
    public async Task AllWorkspaceAgendaEditorUsesRequestedResourceWithoutChangingSelectedWorkspace()
    {
        using var handler = new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities")) return Json(new PagingCapabilitiesDto(1, 50, 100, ["tags"]));
            Assert.StartsWith("/api/v1/workspaces/8/tags", request.RequestUri.AbsolutePath);
            return Json(new PageDto<TaskTagDto>([new() { Id = 10, WorkspaceId = 8, Name = "Other authorized workspace" }], null, "1", 1));
        });
        var factory = Create(handler, out var selection);
        using var session = await factory.OpenTagSessionAsync(8);
        Assert.Equal(8, Assert.Single((await session!.ReadPageAsync("", new(), default)).Items).WorkspaceId);
        Assert.True(session.IsCurrent);
        selection.ChangeWorkspace(8);
        Assert.False(session.IsCurrent);
    }

    private static RemoteWorkspaceTagCatalogService Create(HttpMessageHandler handler, out State workspaceState)
    {
        var workspace = DispatchProxy.Create<IWorkspaceSelectionService, State>();
        workspaceState = (State)(object)workspace;
        return new(new KanbanApiClient(new HttpClient(new AuthHeaderHandler(new Tokens("ambient")) { InnerHandler = handler })
            { BaseAddress = new("https://paging.test/") }), DispatchProxy.Create<IBackendSessionService, State>(), new Tokens("owner"),
            workspace, DispatchProxy.Create<IWorkspaceDataModeService, State>());
    }

    [Fact]
    public async Task MalformedCreateAcknowledgmentCannotBecomeConfirmedSelection()
    {
        using var handler = new Handler(request => request.RequestUri!.AbsolutePath.EndsWith("capabilities")
            ? Json(new PagingCapabilitiesDto(1, 50, 100, ["tags"]))
            : Json(new TaskTagDto { Id = 0, WorkspaceId = 3, Name = "Unconfirmed" }));
        using var session = await Create(handler, out _).OpenTagSessionAsync(3);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session!.SaveAsync(
            new() { WorkspaceId = 3, Name = "Unconfirmed" }, default));
    }

    private static TaskTagDto Tag() => new() { Id = 9, WorkspaceId = 3, Name = "Far", ColorHex = "#112233" };
    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    private sealed class Tokens(string value) : IApiAccessTokenProvider
    {
        public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(value);
    }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }

    public class State : DispatchProxy
    {
        private EventHandler? changed;
        private int workspaceId = 3;
        public void ChangeWorkspace(int value) { workspaceId = value; changed?.Invoke(this, EventArgs.Empty); }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method?.Name)
            {
                case "add_SelectedWorkspaceChanged": case "add_ModeChanged": changed += (EventHandler)args![0]!; return null;
                case "remove_SelectedWorkspaceChanged": case "remove_ModeChanged": changed -= (EventHandler)args![0]!; return null;
                case "get_CurrentWorkspaceId": return workspaceId;
                case "get_IsCloudMode": return true;
                case "get_AuthenticationGeneration": return 1L;
                case "GetRememberedUser": return new AuthUserDto { Id = 7 };
                case "CommitAccountState":
                    if ((int)args![0]! != 7 || (long)args[1]! != 1) throw new OperationCanceledException();
                    ((Action)args[2]!)(); return null;
                default: throw new NotSupportedException(method?.Name);
            }
        }
    }
}
