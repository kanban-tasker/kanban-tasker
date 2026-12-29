using System.Net;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class AiWorkspaceContextPagingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContextSeekUsesExistingRealBoardAnchorAndBeforeQueries(bool preceding)
    {
        var requests = 0;
        using var handler = new Handler(request =>
        {
            requests++;
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, ["boards", "board-anchors", "board-before-anchors"]));
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            Assert.EndsWith("/workspaces/11/boards", request.RequestUri.AbsolutePath);
            Assert.Contains("pageSize=50", request.RequestUri.Query);
            Assert.Contains(preceding ? "beforeBoardId=8" : "anchorBoardId=8", request.RequestUri.Query);
            Assert.DoesNotContain(preceding ? "anchorBoardId" : "beforeBoardId", request.RequestUri.Query);
            Assert.Contains("query=Server%20match", request.RequestUri.Query);
            return Json(new PageDto<BoardSummaryDto>([new(preceding ? 7 : 8, 11, "Server match", "", DateTimeOffset.UtcNow, null, 0)],
                null, "v1", 1000, IsAnchoredWindow: true));
        });
        var page = await Create(handler, out _).ReadContextOptionsAsync(11, "Server match", new(), new(7, 1), default,
            anchorBoardId: preceding ? null : 8, beforeBoardId: preceding ? 8 : null);
        Assert.Equal(2, requests);
        Assert.Equal(1000, page.TotalCount);
        Assert.Single(page.Items);
    }

    [Fact]
    public async Task MissingReverseCapabilityFailsVisiblyBeforeAnyBoardRead()
    {
        var requests = 0;
        using var handler = new Handler(_ =>
        {
            requests++;
            return Json(new PagingCapabilitiesDto(1, 50, 100, ["boards"]));
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(handler, out _)
            .ReadContextOptionsAsync(11, "", new(), new(7, 1), default));
        Assert.Equal(1, requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ContextSeekRejectsWrongWorkspaceOrSeekMetadata(bool wrongWorkspace)
    {
        using var handler = new Handler(request => request.RequestUri!.AbsolutePath.EndsWith("capabilities")
            ? Json(new PagingCapabilitiesDto(1, 50, 100, ["boards", "board-anchors", "board-before-anchors"]))
            : Json(new PageDto<BoardSummaryDto>([new(8, wrongWorkspace ? 12 : 11, "Board", "", DateTimeOffset.UtcNow, null, 0)],
                null, "v1", 1, IsAnchoredWindow: wrongWorkspace)));
        await Assert.ThrowsAsync<InvalidDataException>(() => Create(handler, out _)
            .ReadContextOptionsAsync(11, "", new(), new(7, 1), default, anchorBoardId: 8));
    }
}
