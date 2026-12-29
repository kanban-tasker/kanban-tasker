using System.Net;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.DataMode;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AttachmentDeleteAndDownloadUseCapturedToken(bool download)
    {
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            Assert.StartsWith("/api/v1/workspaces/11/tasks/77/attachments/4", request.RequestUri!.AbsolutePath);
            Assert.Equal(download ? HttpMethod.Post : HttpMethod.Delete, request.Method);
            // A denied link proves identity without contacting a blob provider.
            return new(download ? HttpStatusCode.Forbidden : HttpStatusCode.NoContent);
        });
        var auth = new AuthHeaderHandler(new TokenProvider("replacement-token")) { InnerHandler = transport };
        var reader = new RemoteBoardReadService(new KanbanApiClient(new HttpClient(auth) { BaseAddress = new("https://paging.test/") }),
            DispatchProxy.Create<IWorkspaceContext, BoardsDiscoveryPagingTests.Source>(),
            DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>(), new TokenProvider("owner-token"));
        using var target = new MemoryStream();
        if (download)
            await Assert.ThrowsAsync<KanbanApiException>(() => reader.DownloadOwnedAttachmentAsync(11, 77, 4, target, default, new(7, 1)));
        else
            await reader.DeleteOwnedAttachmentAsync(11, 77, 4, default, new(7, 1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AttachmentDeleteAndDownloadCannotDispatchAfterTokenWaitOwnerChange(bool download)
    {
        var session = DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
        var state = (WorkspacesViewModelTests.SessionProxy)(object)session;
        var tokens = new PendingActivityToken();
        using var transport = new Handler(_ => throw new InvalidOperationException("No attachment HTTP request expected."));
        var reader = new RemoteBoardReadService(new KanbanApiClient(new HttpClient(transport) { BaseAddress = new("https://paging.test/") }),
            DispatchProxy.Create<IWorkspaceContext, BoardsDiscoveryPagingTests.Source>(), session, tokens);
        using var target = new MemoryStream();
        var operation = download
            ? reader.DownloadOwnedAttachmentAsync(11, 77, 4, target, default, new(7, 1))
            : reader.DeleteOwnedAttachmentAsync(11, 77, 4, default, new(7, 1));
        state.Id = 8;
        state.Generation = 2;
        tokens.Value.SetResult("replacement-token");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
        Assert.Equal(0, target.Length);
    }
}
