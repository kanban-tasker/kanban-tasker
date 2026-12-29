using Xunit;

namespace KanbanTasker.Diagnostics.Tests;

public sealed class FatalCallbackBoundaryTests
{
    [Fact] public void SuccessfulAndInternallyRecoveredCallbacksProduceNoEvidence()
    {
        var observations = 0;
        FatalCallbackBoundary.Run(() => { }, _ => observations++);
        FatalCallbackBoundary.Run(() => { try { throw new InvalidOperationException(); } catch (InvalidOperationException) { } }, _ => observations++);
        Assert.Equal(0, observations);
    }

    [Theory] [InlineData("none")] [InlineData("io")] [InlineData("access-denied")]
    public void OriginalExceptionEscapesEvenIfObserverFails(string observerFailure)
    {
        var failure = new InvalidOperationException("synthetic");
        var observations = 0;
        var caught = Assert.Throws<InvalidOperationException>(() => FatalCallbackBoundary.Run(
            () => throw failure, _ =>
            {
                observations++;
                if (observerFailure == "io") throw new IOException("diagnostic store unavailable");
                if (observerFailure == "access-denied") throw new UnauthorizedAccessException("diagnostic store denied");
            }));
        Assert.Same(failure, caught); Assert.Equal(1, observations);
    }

    [Fact] public void ObservationOccursBeforeStackUnwinding()
    {
        var unwound = false; var observedBeforeUnwind = false;
        Assert.Throws<InvalidOperationException>(() => FatalCallbackBoundary.Run(
            () => { try { throw new InvalidOperationException(); } finally { unwound = true; } },
            _ => observedBeforeUnwind = !unwound));
        Assert.True(observedBeforeUnwind); Assert.True(unwound);
    }
}
