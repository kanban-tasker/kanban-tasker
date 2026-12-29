using System.Net;
using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteListItemPagingTests
{
    [Theory]
    [InlineData(true, 17, 10)]
    [InlineData(false, 17, 10)]
    [InlineData(true, 0, 9)]
    [InlineData(false, 0, 9)]
    public async Task ItemPagesRejectWrongParentAndInvalidIdentityWithoutFallback(bool modern, int id, int listId)
    {
        var reads = 0;
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return modern
                    ? new(HttpStatusCode.OK) { Content = JsonContent.Create(new PagingCapabilitiesDto(1, 50, 100, ["list-items"])) }
                    : new(HttpStatusCode.NotFound);
            reads++;
            var item = new TaskListItemDto { Id = id, ListId = listId, Notes = "Wrong owner response" };
            return new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new PageDto<TaskListItemDto>([item], null, "v1", 1))
            };
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(transport).ReadAsync(11, 9, new(), new(), new(7, 1), default));
        Assert.Equal(modern ? 1 : 0, reads);
    }

    [Theory]
    [InlineData(9, 12)]
    [InlineData(0, 11)]
    public async Task CatalogPageRejectsWrongWorkspaceAndInvalidIdentity(int id, int workspaceId)
    {
        var reads = 0;
        using var transport = new Handler(request =>
        {
            reads++;
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            Assert.EndsWith("/workspaces/11/lists", request.RequestUri!.AbsolutePath);
            return new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new PageDto<TaskListSummaryDto>(
                    [new(id, workspaceId, "Wrong owner", "", "", "", 0, DateTimeOffset.UtcNow, null, null, 0, 0)], null, "v1", 1))
            };
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(transport).ReadCatalogAsync(11, new(), new(), new(7, 1), default));
        Assert.Equal(1, reads);
    }
}
