using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CloudLegacyTagsCannotReadCompleteCollections(bool canceled)
    {
        var catalogReads = 0;
        using var transport = new Handler(_ => { catalogReads++; return new(HttpStatusCode.NotFound); });
        using var cancellation = new CancellationTokenSource();
        if (canceled) cancellation.Cancel();
        var read = () => Create(transport).ReadLegacyTagsAsync(11, cancellation.Token, new(7, 1));
        if (canceled) await Assert.ThrowsAnyAsync<OperationCanceledException>(read);
        else await Assert.ThrowsAsync<InvalidOperationException>(read);
        Assert.Equal(0, catalogReads);
    }
}
