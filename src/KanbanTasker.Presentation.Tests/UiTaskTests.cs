using KanbanTasker.Presentation;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class UiTaskTests
{
    [Fact]
    public async Task ObserverTracksDeferredCompletionAndHandlesStaleSearchAndFailure()
    {
        var operation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observing = UiTask.ObserveAsync(operation.Task);
        Assert.False(observing.IsCompleted);
        operation.SetResult();
        await observing;
        await UiTask.ObserveAsync(Task.FromCanceled(new CancellationToken(true)));
        var fault = Task.FromException(new InvalidOperationException("synthetic"));
        await UiTask.ObserveAsync(fault);
        Assert.True(fault.IsFaulted);
    }
}
