using System.Net;
using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteListItemPagingTests
{
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task EarlierReadsRequireCapabilityPinnedIdentityAndAnchoredResponse(bool items, bool supported, bool anchored)
    {
        var reads = 0;
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
            {
                var capabilities = items ? new List<string> { "list-items", "list-item-anchors" }
                    : new List<string> { "lists", "list-anchors" };
                if (supported) capabilities.Add(items ? "list-item-before-anchors" : "list-before-anchors");

                return new(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new PagingCapabilitiesDto(1, 50, 100, capabilities))
                };
            }

            reads++;
            Assert.StartsWith("/api/v1/workspaces/11/lists", request.RequestUri.AbsolutePath);
            Assert.Contains(items ? "beforeItemId=80" : "beforeListId=80", request.RequestUri.Query);
            Assert.DoesNotContain(items ? "anchorItemId=" : "anchorListId=", request.RequestUri.Query);

            return new(HttpStatusCode.OK)
            {
                Content = items
                    ? JsonContent.Create(new PageDto<TaskListItemDto>([], null, "v1", 100) { IsAnchoredWindow = anchored })
                    : JsonContent.Create(new PageDto<TaskListSummaryDto>([], null, "v1", 100) { IsAnchoredWindow = anchored })
            };
        });
        var reader = Create(transport);
        async Task Read()
        {
            if (items) await reader.ReadAsync(11, 9, new(), new(), new(7, 1), default, beforeItemId: 80);
            else await reader.ReadCatalogAsync(11, new(), new(), new(7, 1), default, beforeListId: 80);
        }

        if (supported && anchored) await Read();
        else await Assert.ThrowsAsync<InvalidOperationException>(Read);
        Assert.Equal(supported ? 1 : 0, reads);
    }

    [Theory]
    [InlineData(true, 0, null)]
    [InlineData(true, null, 0)]
    [InlineData(true, 1, 2)]
    [InlineData(false, 0, null)]
    [InlineData(false, null, 0)]
    [InlineData(false, 1, 2)]
    public async Task InvalidOrCombinedPositionsNeverDispatch(bool items, int? anchor, int? before)
    {
        var requests = 0;
        using var transport = new Handler(_ =>
        {
            requests++;
            return new(HttpStatusCode.OK);
        });
        var reader = Create(transport);

        if (items)
        {
            await Assert.ThrowsAsync<ArgumentException>(() =>
                reader.ReadAsync(11, 9, new(), new(), new(7, 1), default, anchor, before));
        }
        else
        {
            await Assert.ThrowsAsync<ArgumentException>(() =>
                reader.ReadCatalogAsync(11, new(), new(), new(7, 1), default, anchor, before));
        }

        Assert.Equal(0, requests);
    }
}
