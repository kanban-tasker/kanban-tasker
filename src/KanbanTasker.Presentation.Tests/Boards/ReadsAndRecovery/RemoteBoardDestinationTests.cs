using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task DestinationSeeksUseActualCapabilitiesAndExactAnchoredMetadata(bool list, bool preceding)
    {
        var requests = 0;
        using var transport = new Handler(request =>
        {
            requests++;
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100,
                    ["lists", "list-anchors", "list-before-anchors", "configured-columns", "configured-column-anchors"]));
            Assert.Contains("query=Server%20match", request.RequestUri.Query);
            var key = list ? "List" : "Column";
            Assert.Contains($"{(preceding ? "before" : "anchor")}{key}Id=80", request.RequestUri.Query);
            Assert.DoesNotContain($"{(preceding ? "anchor" : "before")}{key}Id", request.RequestUri.Query);
            if (list)
                return Json(new PageDto<TaskListSummaryDto>([], null, "v1", 1000, IsAnchoredWindow: true));
            return Json(new PageDto<ConfiguredColumnDto>([], null, "v1", 1000, IsAnchoredWindow: true));
        });
        var session = Create(transport);
        if (list)
            await session.ReadCopyListsAsync(11, "Server match", new(), new(7, 1), default,
                anchorListId: preceding ? null : 80, beforeListId: preceding ? 80 : null);
        else
            await session.ReadMoveColumnsAsync(11, 7, "Server match", new(), new(7, 1), default,
                anchorColumnId: preceding ? null : 80, beforeColumnId: preceding ? 80 : null);
        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task BoardDestinationsUseSearchCursorAndPinnedAccountWithoutFullCatalogs()
    {
        var reads = 0;
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("capabilities")) return Json(new PagingCapabilitiesDto(1, 50, 100, ["lists", "configured-columns"]));
            reads++;
            if (path.EndsWith("/items/from-task")) return Json(new TaskListItemDto { Id = 42, ListId = 3 });
            Assert.Contains("query=Beyond%20first", request.RequestUri.Query);
            Assert.Contains("cursor=next", request.RequestUri.Query);
            if (path.EndsWith("/lists")) return Json(new PageDto<TaskListSummaryDto>([], null, "v1", 250));
            Assert.EndsWith("/boards/7/configured-columns", path);
            return Json(new PageDto<ConfiguredColumnDto>([new(80, 7, "Beyond first", 80)], null, "v1", 250));
        });
        var session = Create(transport);
        await session.ReadCopyListsAsync(11, "Beyond first", new() { Cursor = "next" }, new(7, 1), default);
        await session.ReadMoveColumnsAsync(11, 7, "Beyond first", new() { Cursor = "next" }, new(7, 1), default);
        Assert.Equal(42, (await session.CopyTaskToListAsync(11, 9, 3, new(7, 1), default)).Id);
        Assert.Equal(3, reads);
    }
}
