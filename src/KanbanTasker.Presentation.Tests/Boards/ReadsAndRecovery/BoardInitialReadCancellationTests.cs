using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InitialCapabilityTransportFailurePublishesOnlyForUncanceledLoad(bool cancelLoad)
    {
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = CreateProxy<ICompleteBoardPages>(method =>
        {
            Assert.Equal(nameof(IClientBoardTaskSession.SupportsBoardTaskPagesAsync), method.Name);
            return pending.Task;
        });
        var model = InitialBoardModel(CreateProxy<IBoardReadService>());
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        using var cancellation = new CancellationTokenSource();

        var loading = model.InitializeAsync(true, cancellation.Token);
        if (cancelLoad)
        {
            cancellation.Cancel();
        }

        pending.SetException(new KanbanApiUnavailableException("Late backend transport failure"));
        await loading.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(!cancelLoad, model.HasLoadError);
        if (!cancelLoad)
        {
            Assert.Contains("Late backend transport failure", model.LoadErrorMessage);
        }

        Assert.False(model.IsLoading);
        Assert.False(model.IsProgressRingActive);
        Assert.False(model.UsesTaskPages);
    }
}
