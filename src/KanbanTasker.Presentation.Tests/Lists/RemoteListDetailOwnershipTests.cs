using System.Net;
using System.Net.Http.Json;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteListItemPagingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CloudLegacyCatalogCannotReadCompleteCollections(bool canceled)
    {
        var reads = 0;
        using var transport = new Handler(_ => { reads++; return new(HttpStatusCode.NotFound); });
        using var cancellation = new CancellationTokenSource();
        if (canceled) cancellation.Cancel();
        var read = () => Create(transport).ReadLegacyListsAsync(11, new(7, 1), cancellation.Token);
        if (canceled) await Assert.ThrowsAnyAsync<OperationCanceledException>(read);
        else await Assert.ThrowsAsync<InvalidOperationException>(read);
        Assert.Equal(0, reads);
    }

    [Theory]
    [InlineData(17, 9)]
    [InlineData(17, 99)]
    public async Task ListDetailUsesPinnedOwnerAndValidatesIdentity(int itemId, int listId)
    {
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            Assert.Equal("/api/v1/workspaces/11/lists/9/items/17", request.RequestUri!.AbsolutePath);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new TaskListItemDto { Id = itemId, ListId = listId }) };
        });
        var read = () => Create(transport).ReadItemAsync(11, 9, 17, new(7, 1), default);
        if (listId == 9) Assert.Equal(17, (await read())!.Id);
        else await Assert.ThrowsAsync<InvalidOperationException>(read);
    }
}
