using System.Net;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.DataMode;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    private static PagingCapabilitiesDto WindowCapabilities => new(1, 50, 100,
        ["tasks", "task-metadata", "atomic-column-rename", "task-before-anchors"]);

    [Fact]
    public async Task BackwardPagesReuseOneShortLivedObservationButAuthorizeEveryPage()
    {
        var capabilities = 0;
        var pages = 0;
        var clock = new CapabilityClock();
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
            {
                capabilities++;
                return Json(WindowCapabilities);
            }
            pages++;
            return Json(new PageDto<TaskSummaryDto>([], null, "v1", 200, IsAnchoredWindow: true));
        });
        var reader = Create(transport, clock);
        Assert.True(await reader.SupportsTaskPagesAsync(11, default, new(7, 1)));
        for (var index = 0; index < 20; index++)
            await reader.ReadTasksPageAsync(11, new() { BoardId = 7, BeforeTaskId = 80 }, new(), default, new(7, 1));
        Assert.Equal(1, capabilities);
        Assert.Equal(20, pages);
        clock.Now += TimeSpan.FromMinutes(1);
        await reader.ReadTasksPageAsync(11, new() { BoardId = 7, BeforeTaskId = 80 }, new(), default, new(7, 1));
        Assert.Equal(2, capabilities);
        Assert.Equal(21, pages);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task FailedObservationIsNeverCached(int status)
    {
        var calls = 0;
        using var transport = new Handler(_ => ++calls == 1 ? new((HttpStatusCode)status) : Json(WindowCapabilities));
        var reader = Create(transport);
        await Assert.ThrowsAsync<KanbanApiException>(() => reader.SupportsTaskPagesAsync(11, default, new(7, 1)));
        Assert.True(await reader.SupportsTaskPagesAsync(11, default, new(7, 1)));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task CachedDeploymentSupportCannotGrantDeniedTaskAccess()
    {
        var pages = 0;
        using var transport = new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities")) return Json(WindowCapabilities);
            pages++;
            return new(HttpStatusCode.Forbidden);
        });
        var reader = Create(transport);
        Assert.True(await reader.SupportsTaskPagesAsync(11, default, new(7, 1)));
        await Assert.ThrowsAsync<KanbanApiException>(() => reader.ReadTasksPageAsync(11,
            new() { BoardId = 7, BeforeTaskId = 80 }, new(), default, new(7, 1)));
        Assert.Equal(1, pages);
    }

    [Fact]
    public async Task AuthenticationGenerationChangeNeedsANewObservationAndRejectsOldOwner()
    {
        var calls = 0;
        using var transport = new Handler(_ => { calls++; return Json(WindowCapabilities); });
        var reader = CapabilityReader(transport, out var owner);
        Assert.True(await reader.SupportsTaskPagesAsync(11, default, new(7, 1)));
        owner.Generation = 2;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.SupportsTaskPagesAsync(11, default, new(7, 1)));
        Assert.True(await reader.SupportsTaskPagesAsync(11, default, new(7, 2)));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task ConcurrentOwnedChecksShareOnlyTheSuccessfulObservation()
    {
        var held = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var transport = new CapabilityHandler(_ => { calls++; return held.Task; });
        var reader = Create(transport);
        var first = reader.SupportsTaskPagesAsync(11, default, new(7, 1));
        var second = reader.SupportsTaskPagesAsync(11, default, new(7, 1));
        Assert.Equal(1, calls);
        held.SetResult(Json(WindowCapabilities));
        Assert.All(await Task.WhenAll(first, second), Assert.True);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task LateOldOwnerReplyCannotPopulateTheNewOwnersObservation()
    {
        var held = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var transport = new CapabilityHandler(_ => ++calls == 1 ? held.Task : Task.FromResult(Json(WindowCapabilities)));
        var reader = CapabilityReader(transport, out var owner);
        var first = reader.SupportsTaskPagesAsync(11, default, new(7, 1));
        owner.Generation = 2;
        held.SetResult(Json(WindowCapabilities));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.True(await reader.SupportsTaskPagesAsync(11, default, new(7, 2)));
        Assert.Equal(2, calls);
    }

    private static RemoteBoardReadService CapabilityReader(HttpMessageHandler transport,
        out WorkspacesViewModelTests.SessionProxy owner)
    {
        var session = DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
        owner = (WorkspacesViewModelTests.SessionProxy)(object)session;
        return new(new KanbanApiClient(new HttpClient(transport) { BaseAddress = new("https://paging.test/") }),
            DispatchProxy.Create<IWorkspaceContext, BoardsDiscoveryPagingTests.Source>(), session, new TokenProvider("owner-token"));
    }

    private sealed class CapabilityClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 10, 2, 15, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class CapabilityHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request).WaitAsync(cancellationToken);
    }
}
