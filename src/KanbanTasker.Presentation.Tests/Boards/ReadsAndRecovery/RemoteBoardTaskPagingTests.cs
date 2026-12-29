using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Fact]
    public async Task TaskPageAndCompleteMetadataArePinnedAndBounded()
    {
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("capabilities")) return Json(new PagingCapabilitiesDto(1, 50, 100, ["tasks", "task-metadata", "atomic-column-rename"]));
            if (path.EndsWith("metadata")) return Json(new TaskMetadataDto { Id = 77, BoardId = 7, Description = new string('n', 6000) });
            Assert.EndsWith("/tasks", path);
            Assert.Contains("query=far%20match", request.RequestUri.Query);
            return Json(new PageDto<TaskSummaryDto>([], "next", "v1", 300));
        });
        var reader = Create(transport);
        Assert.True(await reader.SupportsTaskPagesAsync(11, default, new(7, 1)));
        Assert.Equal(300, (await reader.ReadTasksPageAsync(11, new() { BoardId = 7, Query = "far match" }, new(), default, new(7, 1))).TotalCount);
        Assert.Equal(6000, (await reader.ReadTaskMetadataAsync(11, 77, default, new(7, 1))).Description.Length);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task TaskCapabilityFailureCannotFallBackToFullReads(HttpStatusCode status)
    {
        using var transport = new Handler(_ => new(status));
        await Assert.ThrowsAsync<KanbanApiException>(() => Create(transport).SupportsTaskPagesAsync(11, default, new(7, 1)));
    }
}
