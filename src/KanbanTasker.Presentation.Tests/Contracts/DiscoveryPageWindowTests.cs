using KanbanTasker.Presentation.Paging;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class DiscoveryPageWindowTests
{
    [Fact]
    public void ResetDistinguishesNewQueryFromWindowEvictionAndForgetsOldViewport()
    {
        var window = new DiscoveryPageWindow();
        window.RememberVisible(220);
        window.Publish("first", 1);
        var reset = window.ResetGeneration;
        window.Publish("next", 51);
        Assert.Equal(reset, window.ResetGeneration);
        Assert.Equal(220, window.VisibleId);

        window.Reset();
        Assert.Equal(reset + 1, window.ResetGeneration);
        Assert.Null(window.VisibleId);
        Assert.Null(window.Capture(null));
        window.Publish("search", 500);
        Assert.Equal(reset + 1, window.ResetGeneration);
    }

    [Fact]
    public void MovingViewportCannotChangeContinuationScope()
    {
        var window = new DiscoveryPageWindow();
        window.RememberVisible(60);
        Assert.Equal(60, window.Capture(null));
        window.RememberVisible(90);
        Assert.Equal(60, window.Capture("next"));
        Assert.Equal(90, window.Capture(null));
        window.Reset();
        Assert.Null(window.Capture(null));
    }

    [Fact]
    public void OnlyNewNonemptyWindowRequestsViewportRestore()
    {
        var window = new DiscoveryPageWindow();
        Assert.False(window.Publish(null, null));
        Assert.True(window.Publish("one", 50));
        Assert.False(window.Publish("one", 50));
        Assert.True(window.Publish("two", 50));
        var oldGeneration = window.Generation;
        window.Reset();
        Assert.NotEqual(oldGeneration, window.Generation);
        Assert.True(window.Publish("two", 50));
    }
}
