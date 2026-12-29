using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditorColumnSelectionUsesOwnedTokenAndExactSelectionRoute(bool byId)
    {
        var reads = 0;
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, ["configured-columns", "configured-column-anchors"]));
            reads++;
            Assert.Equal("/api/v1/workspaces/11/boards/7/configured-columns/selection", request.RequestUri.AbsolutePath);
            Assert.Equal(byId ? "?columnId=99" : "?name=Far%20choice", request.RequestUri.Query);
            return Json(new ConfiguredColumnSelectionDto(new(99, 7, "Far choice", 99), "Open", "v1", new(1, 7, "Open", 1)));
        });
        var reader = Create(transport);
        var result = byId
            ? await reader.ReadEditorColumnByIdAsync(11, 7, 99, new(7, 1), default)
            : await reader.ReadEditorColumnSelectionAsync(11, 7, "Far choice", new(7, 1), default);
        Assert.Equal(99, result.Selected?.Id);
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task EditorColumnSelectionMissingCapabilityNeverFallsBackToAllColumns()
    {
        var requests = 0;
        using var transport = new Handler(request =>
        {
            requests++;
            Assert.EndsWith("capabilities", request.RequestUri!.AbsolutePath);
            return Json(new PagingCapabilitiesDto(1, 50, 100, ["configured-columns"]));
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Create(transport).ReadEditorColumnSelectionAsync(11, 7, "Open", new(7, 1), default));
        Assert.Equal(1, requests);
    }
}
