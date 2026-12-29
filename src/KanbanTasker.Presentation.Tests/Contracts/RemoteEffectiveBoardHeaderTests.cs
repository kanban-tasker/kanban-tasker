using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Fact]
    public async Task EffectiveHeaderReadIsCanonicalReversibleAndPinned()
    {
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities")) return Json(new PagingCapabilitiesDto(1, 50, 100,
                ["effective-board-columns", "task-effective-columns", "task-effective-column-move", "effective-column-before-anchors", "effective-column-first-id"]));
            Assert.Equal("/api/v1/workspaces/11/boards/7/effective-columns", request.RequestUri.AbsolutePath);
            Assert.Contains("beforeColumnId=99", request.RequestUri.Query);
            Assert.DoesNotContain("anchorColumnId=", request.RequestUri.Query);
            Assert.Contains("query=far%20match", request.RequestUri.Query);
            return Json(new PageDto<BoardColumnSummaryDto>([
                new(88, 7, "Same", "", 0, 0, 300, "", false, false, false, 0)
                    { DefaultCategory = "Same", FirstConfiguredColumnId = 1 }
            ], null, "v1", 1000, IsAnchoredWindow: true));
        });
        IClientEffectiveBoardPageReader reader = Create(transport);
        var page = await reader.ReadEffectiveBoardColumnsPageAsync(11, 7, new() { Query = "far match" },
            new() { PageSize = 50 }, null, 99, default, new(7, 1));
        Assert.Equal(1, Assert.Single(page.Items).FirstConfiguredColumnId);
    }

    [Theory]
    [InlineData("effective-column-first-id")]
    [InlineData("effective-column-before-anchors")]
    [InlineData("effective-board-columns")]
    [InlineData("task-effective-columns")]
    [InlineData("task-effective-column-move")]
    public async Task IncompatibleEffectiveContractCannotFallBackToLegacyOrFullHeaders(string missing)
    {
        var requests = 0;
        using var transport = new Handler(request =>
        {
            requests++;
            Assert.EndsWith("/paging/capabilities", request.RequestUri!.AbsolutePath);
            string[] capabilities = ["effective-board-columns", "task-effective-columns", "task-effective-column-move",
                "effective-column-before-anchors", "effective-column-first-id"];
            return Json(new PagingCapabilitiesDto(1, 50, 100, capabilities.Where(value => value != missing).ToArray()));
        });
        IClientEffectiveBoardPageReader reader = Create(transport);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadEffectiveBoardColumnsPageAsync(11, 7,
            new(), new(), null, null, default, new(7, 1)));
        Assert.Equal(1, requests);
    }
}
