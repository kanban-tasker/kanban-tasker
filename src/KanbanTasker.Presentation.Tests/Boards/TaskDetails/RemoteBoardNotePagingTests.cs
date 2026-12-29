using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Fact]
    public async Task NoteHistoryUsesPagedRouteAndPinnedIdentity()
    {
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, ["task-notes"]));
            Assert.EndsWith("/workspaces/11/tasks/77/notes", request.RequestUri.AbsolutePath);
            Assert.Contains("cursor=older", request.RequestUri.Query);
            return Json(new PageDto<TaskNoteVersionDto>([new() { Id = 8, TaskId = 77, Content = "Historical content" }], null, "v1", 90));
        });
        var result = await Create(transport).ReadNoteHistoryPageAsync(11, 77, new() { Cursor = "older" }, default, new(7, 1));
        Assert.Equal(90, result.TotalCount);
        Assert.Equal("Historical content", Assert.Single(result.Items).Content);
    }

    [Fact]
    public async Task AbsentCapabilityCannotFabricateEmptyNotebookHistory()
    {
        var requests = 0;
        using var transport = new Handler(_ => { requests++; return new(HttpStatusCode.NotFound); });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(transport).ReadNoteHistoryPageAsync(11, 77, new(), default, new(7, 1)));
        Assert.Equal(1, requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task NoteCapabilityErrorsCannotBecomeEmptySuccess(HttpStatusCode status)
    {
        using var transport = new Handler(_ => new(status));
        await Assert.ThrowsAsync<KanbanApiException>(() => Create(transport).ReadNoteHistoryPageAsync(11, 77, new(), default, new(7, 1)));
    }
}
