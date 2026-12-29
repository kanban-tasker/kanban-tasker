using System.Net;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CloudLegacyBoardEntryPointsRejectBeforeReadingCompleteCollections(bool configuration)
    {
        var requests = 0;
        using var transport = new Handler(_ => { requests++; return new(HttpStatusCode.NotFound); });
        var reader = Create(transport);

        if (configuration)
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                reader.ReadLegacyBoardConfigurationAsync(11, 7, default, new(7, 1)));
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                reader.ReadLegacyBoardTasksAsync(11, 7, false, default, new(7, 1)));

        Assert.Equal(0, requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CloudLegacyBoardEntryPointsRespectCancellationBeforeContractError(bool configuration)
    {
        var requests = 0;
        using var transport = new Handler(_ => { requests++; return new(HttpStatusCode.OK); });
        var reader = Create(transport);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        if (configuration)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                reader.ReadLegacyBoardConfigurationAsync(11, 7, cancellation.Token, new(7, 1)));
        else
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                reader.ReadLegacyBoardTasksAsync(11, 7, false, cancellation.Token, new(7, 1)));

        Assert.Equal(0, requests);
    }
}
