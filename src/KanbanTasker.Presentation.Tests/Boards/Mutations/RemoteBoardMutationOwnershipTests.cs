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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BoardSaveAndDeletePinInitiatingToken(bool delete)
    {
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            Assert.Equal("/api/v1/workspaces/11/boards/7", request.RequestUri!.AbsolutePath);
            Assert.Equal(delete ? HttpMethod.Delete : HttpMethod.Patch, request.Method);
            return delete ? new(HttpStatusCode.NoContent) : Json(new BoardDto { Id = 7, WorkspaceId = 11, Name = "Saved" });
        });
        var auth = new AuthHeaderHandler(new TokenProvider("replacement-token")) { InnerHandler = transport };
        var reader = new RemoteBoardReadService(new KanbanApiClient(new HttpClient(auth) { BaseAddress = new("https://paging.test/") }),
            DispatchProxy.Create<IWorkspaceContext, BoardsDiscoveryPagingTests.Source>(),
            DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>(), new TokenProvider("owner-token"));
        if (delete) await reader.DeleteOwnedBoardAsync(11, 7, new(7, 1), default);
        else Assert.Equal("Saved", (await reader.SaveOwnedBoardAsync(11, new() { Id = 7, WorkspaceId = 11 }, new(7, 1), default)).Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BoardWriteStopsIfOwnerChangesDuringTokenAcquisition(bool delete)
    {
        var session = DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
        var state = (WorkspacesViewModelTests.SessionProxy)(object)session;
        var tokens = new PendingActivityToken();
        using var transport = new Handler(_ => throw new InvalidOperationException("No board HTTP dispatch expected."));
        var reader = new RemoteBoardReadService(new KanbanApiClient(new HttpClient(transport) { BaseAddress = new("https://paging.test/") }),
            DispatchProxy.Create<IWorkspaceContext, BoardsDiscoveryPagingTests.Source>(), session, tokens);
        var pending = delete ? reader.DeleteOwnedBoardAsync(11, 7, new(7, 1), default)
            : reader.SaveOwnedBoardAsync(11, new() { Id = 7, WorkspaceId = 11 }, new(7, 1), default);
        state.Generation++;
        tokens.Value.SetResult("replacement-token");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }
}
