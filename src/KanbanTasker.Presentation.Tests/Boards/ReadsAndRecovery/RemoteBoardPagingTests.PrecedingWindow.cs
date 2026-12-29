using System.Net;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task PrecedingTaskWindowRequiresCapabilityAndAnchoredReply(bool supported, bool anchored)
    {
        var reads = 0;
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, supported ? ["tasks", "task-before-anchors"] : ["tasks"]));
            reads++;
            Assert.Equal("/api/v1/workspaces/11/tasks", request.RequestUri.AbsolutePath);
            Assert.Contains("beforeTaskId=80", request.RequestUri.Query);
            Assert.Contains("columnGroup=OPEN", request.RequestUri.Query);
            Assert.Contains("cursor=earlier", request.RequestUri.Query);
            Assert.DoesNotContain("anchorTaskId", request.RequestUri.Query);
            return Json(new PageDto<TaskSummaryDto>([], null, "v1", 200) { IsAnchoredWindow = anchored });
        });
        var read = () => Create(transport).ReadTasksPageAsync(11,
            new() { BoardId = 7, ColumnGroup = "OPEN", BeforeTaskId = 80 }, new() { Cursor = "earlier" }, default, new(7, 1));
        if (supported && anchored) Assert.True((await read()).IsAnchoredWindow);
        else await Assert.ThrowsAsync<InvalidOperationException>(read);
        Assert.Equal(supported ? 1 : 0, reads);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    public async Task MissingPrecedingContractNeverTreatsBackwardReadAsForward(HttpStatusCode status)
    {
        var calls = 0;
        using var transport = new Handler(_ => { calls++; return new(status); });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(transport).ReadTasksPageAsync(11,
            new() { BoardId = 7, BeforeTaskId = 80 }, new(), default, new(7, 1)));
        Assert.Equal(1, calls);
    }
}
